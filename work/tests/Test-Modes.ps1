# 推測モードと zip モードの統合試験（H・I）。
#   Estimate  JDK だけで推定し、同じ WAR を base64 モードで測った値と比べる
#   Zip       同梱の公開版 JAR から EAP の zip と同じ並びの zip を作り、その zip だけで測る（製品の zip は使わない）
# 本物の zip で試すときは、-OldZip、-NewZip、-NewManagerZip を渡す（Zip の最後に、その zip での測定を加える）。
param([string]$ResultDir, [string]$ToolRoot, [Parameter(Mandatory = $true)][string]$JdkHome, [Parameter(Mandatory = $true)][string]$WorkRoot,
    [ValidateSet('Estimate', 'Zip')][string]$Part = 'Estimate', [string]$OldZip, [string]$NewZip, [string]$NewManagerZip)
Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
if (-not $ResultDir) { $ResultDir = Join-Path $PSScriptRoot 'results' }
if (-not $ToolRoot) { $ToolRoot = Split-Path -Parent $PSScriptRoot }
Import-Module (Join-Path $ToolRoot 'modules\JspAudit.Core.psm1') -Force -DisableNameChecking
Import-Module (Join-Path $PSScriptRoot 'lib\TestLib.psm1') -Force -DisableNameChecking
Import-JspAuditCore
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
Start-TestGroup "Modes-$Part" $ResultDir
$wars = Join-Path $WorkRoot 'wars'
[void](& (Join-Path $PSScriptRoot 'New-TestWar.ps1') -OutDir $wars -Name main, patterns, steps)

# Base64 の JAR と、公開版の一覧をすべて除いたツールの写し。この状態で動けば、Base64 を使っていないことになる
$bare = Join-Path $WorkRoot 'tool-without-jars'
foreach ($f in Get-ChildItem -LiteralPath $ToolRoot -Recurse -File) {
    $rel = $f.FullName.Substring($ToolRoot.TrimEnd('\').Length + 1)
    if ($rel -notmatch '^(JspAudit\.ps1|modules\\|src\\|engine\\)' -or $rel -match '\.b64$|^engine\\(public|helper)\\|jars\.sha256$') { continue }
    $to = Join-Path $bare $rel; [void][IO.Directory]::CreateDirectory((Split-Path -Parent $to)); Copy-Item -LiteralPath $f.FullName -Destination $to
}
$base = @{ OutDir = (Join-Path $WorkRoot 'out'); Java = $JdkHome; TrustWar = $true }
function Begin([hashtable]$More, [string]$Tool) { $a = $base.Clone(); foreach ($k in $More.Keys) { $a[$k] = $More[$k] }; Start-Audit $a $Tool }

function Compare-Lane($Left, [string]$LeftLane, $Right, [string]$RightLane) {
    <# 同じページ・タグどうしの状態と最大メソッドを比べる。戻り値: 対象数、状態の違う対象、値の差（%）の一覧 #>
    $r = [pscustomobject]@{ Count = 0; Differ = (New-Object System.Collections.ArrayList); Errors = (New-Object System.Collections.ArrayList); Same = 0; Measured = 0 }
    foreach ($u in (Get-Lane $Left $LeftLane).units) {
        $v = Get-Unit $Right $RightLane $u.key; $r.Count++
        if ($null -eq $v -or $u.state -ne $v.state) { [void]$r.Differ.Add("$($u.key): $($u.state) / $(if ($v) { $v.state } else { 'なし' })"); continue }
        if ($null -eq $u.max) { continue }
        $r.Measured++
        if ($u.max -eq $v.max) { $r.Same++ }
        [void]$r.Errors.Add([pscustomobject]@{ Key = $u.key; Percent = [Math]::Abs($u.max - $v.max) * 100.0 / $v.max; Text = "$($u.key) $($v.max) → $($u.max)" })
    }
    $r
}

if ($Part -eq 'Estimate') {
    # 作業フォルダーは既定では利用者名の下にある。日本語や記号を含む場所でも動くことを、ここで確かめる
    $work = Join-Path $WorkRoot '作業 (推測&JDK) 100%'
    $jobs = @{}
    foreach ($w in 'main', 'patterns', 'steps') {
        $war = Join-Path $wars "$w.war"
        $jobs["$w-est"] = Begin @{ War = $war; Mode = 'Estimate'; WorkDir = $work } $bare
        $jobs["$w-ref"] = Begin @{ War = $war; Mode = 'Base64'; WorkDir = (Join-Path $WorkRoot 'work-ref') } $ToolRoot
    }
    $all = New-Object System.Collections.ArrayList; $same = 0; $n = 0
    foreach ($w in 'main', 'patterns', 'steps') {
        $e = Wait-Audit $jobs["$w-est"]; $b = Wait-Audit $jobs["$w-ref"]
        Add-Case "H-$w-run" "Base64 の JAR が無いツールでも、推測モードで最後まで実行できる（$w.war）" "$($b.Exit)/完了,完了" "$($e.Exit)/$((Get-Lane $e.Data 'estOld').status),$((Get-Lane $e.Data 'estNew').status)" $(if ($e.Info) { $e.Info.json } else { $e.Text })
        foreach ($s in 'Old', 'New') {
            $c = Compare-Lane $e.Data "est$s" $b.Data "ref$s"
            # iftags-290 は 8.1.9 で上限まで 116 bytes。推定でも判定が一致することまで見る
            Add-Case "H-$w-state-$s" "成功・上限超過・失敗の判定が base64 モードと一致する（$w.war、$($c.Count) 件）" '' (@($c.Differ) -join ' ; ') $e.Info.json
            [void]$all.AddRange($c.Errors); $same += $c.Same; $n += $c.Measured
        }
        if ($w -eq 'main') { $main = $e }
    }
    $max = @($all | Sort-Object Percent -Descending)[0]
    $mean = ($all | Measure-Object Percent -Average).Average
    Add-Case 'H-error' "最大メソッドの誤差が 2% 以内（$n 件。同じ値 $same 件、平均 $('{0:N3}' -f $mean)%、最大 $('{0:N2}' -f $max.Percent)%: $($max.Text)）" $true ($max.Percent -le 2) ((@($all | Sort-Object Percent -Descending)[0..9] | ForEach-Object { $_.Text }) -join ' ; ')
    $d = $main.Data
    Add-Case 'H-no-engine' 'Base64 を復元せず、Jastow・ECJ も読み込まない' 'False/0' "$(Test-Path -LiteralPath (Join-Path $work 'engine'))/$(@((Get-Lane $d 'estOld').engine.classes).Count)"
    Add-Case 'H-blank' '製品の欄に推定値を転記しない' 0 (@(foreach ($l in 'old', 'new') { foreach ($u in (Get-Lane $d $l).units) { if ($null -ne $u.max) { $u } } }).Count)
    $over = Get-Unit $d 'estNew' '/limit/over.jsp'
    Add-Case 'H-over' '上限を超えた JSP には、推定の大きさを示す' $true ("$($over.detail)" -match '推定 6\d,\d{3} バイト') "$($over.detail)"
    Add-Case 'H-console' '画面の出力で、推定値であることを示す' $true ($main.Text -like '*推測モード: 大きさはすべて推定値*') $main.Text
    $book = Read-Xlsx $main.Info.excel
    $bad = @(foreach ($s in '01_調査概要', '02_版間比較', '03_優先調査', '04_JSP一覧') { $text = (@($book[$s].Values | Where-Object { $_[0] -eq 's' } | ForEach-Object { $_[1] }) -join "`n"); if ($text -notlike '*推定値*') { $s }; if ($text -like '*公開版で実測*') { "$s（公開版の文言）" } })
    Add-Case 'H-report' '報告書の各シートで、推定値であることを示し、公開版の実測とは書かない' '' ($bad -join ',') $main.Info.excel
    $x = [IO.Path]::GetFullPath((Join-Path $WorkRoot 'no-jdk')); [void][IO.Directory]::CreateDirectory($x)
    $r = Wait-Audit (Begin @{ War = (Join-Path $wars 'patterns.war'); Mode = 'Estimate'; Java = $x; WorkDir = (Join-Path $WorkRoot 'work-nojdk') } $bare)
    Add-Case 'H-no-jdk' 'JDK のパスが誤っていれば、指定を促す' $true ($r.Text -like '*bin\java.exe がない*' -and $r.Text -like '*JDK 21 のフォルダーを指定する*') $r.Text
}

if ($Part -eq 'Zip') {
    # --- 同梱の公開版 JAR から、EAP の zip と同じ並びの zip を作る ---
    $jars = [JspAudit.BundledJars]::Restore($ToolRoot, (Join-Path $WorkRoot 'work-jars'))
    $catalog = [IO.File]::ReadAllText((Join-Path $ToolRoot 'engine\public\catalog.json'), [Text.Encoding]::UTF8) | ConvertFrom-Json
    $boot = [IO.File]::ReadAllBytes((Join-Path $jars.Dir 'public\boot\jboss-modules-2.1.6.Final.jar'))
    $utf8 = New-Object Text.UTF8Encoding($false)
    function New-Archive([string]$Path, $Files) {
        $fs = [IO.File]::Open($Path, 'Create'); $z = New-Object IO.Compression.ZipArchive($fs, [IO.Compression.ZipArchiveMode]::Create)
        try { foreach ($k in $Files.Keys) { $s = $z.CreateEntry($k, [IO.Compression.CompressionLevel]::Fastest).Open(); $b = $Files[$k]; if ($b -is [string]) { $b = $utf8.GetBytes($b) }; $s.Write($b, 0, $b.Length); $s.Dispose() } } finally { $z.Dispose(); $fs.Dispose() }
        $Path
    }
    function Get-Module([string]$Profile) {
        # 「modules\…\main」ごとの module.xml と JAR
        foreach ($p in 'common', $Profile) {
            $dir = Join-Path $jars.Dir "public\$p\modules"
            foreach ($f in Get-ChildItem -LiteralPath $dir -Recurse -File) { [pscustomobject]@{ Path = $f.FullName.Substring($dir.Length + 1).Replace('\', '/'); File = $f.FullName; Name = $f.Name } }
        }
    }
    $layer = 'modules/system/layers/base/'
    $zips = Join-Path $WorkRoot 'zips'; [void][IO.Directory]::CreateDirectory($zips)
    $files = [ordered]@{ 'jboss-eap-8.1/version.txt' = "Red Hat JBoss Enterprise Application Platform - Version 8.1`n"; 'jboss-eap-8.1/jboss-modules.jar' = $boot; 'jboss-eap-8.1/bin/standalone.sh' = '#!/bin/sh' }
    foreach ($m in Get-Module 'eap-8.1.0') { $files["jboss-eap-8.1/$layer$($m.Path)"] = [IO.File]::ReadAllBytes($m.File) }
    $server = New-Archive (Join-Path $zips 'jboss-eap-8.1.0.zip') $files

    $pack = [ordered]@{ 'feature-pack.xml' = '<feature-pack xmlns="urn:jboss:galleon:feature-pack:3.0" location="org.jboss.eap:wildfly-ee-galleon-pack:8.1.9.GA-redhat-00001"/>' }
    $repo = [ordered]@{ 'r/maven-repository/org/jboss/modules/jboss-modules/2.1.6.Final/jboss-modules-2.1.6.Final.jar' = $boot }
    $versions = New-Object System.Text.StringBuilder("org.jboss.modules:jboss-modules=org.jboss.modules:jboss-modules:2.1.6.Final::jar`n")
    $streams = New-Object System.Text.StringBuilder("---`nschemaVersion: `"1.0.0`"`nname: `"JBoss EAP 8.1 manifest`"`nstreams:`n")
    foreach ($m in Get-Module 'eap-8.1.9') {
        $a = @($catalog.artifacts | Where-Object { $_.file -eq $m.Name })
        if ($a.Count) {
            $g, $id, $v = $a[0].coordinate -split ':'
            $repo["r/maven-repository/$($g.Replace('.', '/'))/$id/$v/$($m.Name)"] = [IO.File]::ReadAllBytes($m.File)
            [void]$versions.Append("${g}:$id=${g}:${id}:0.0.1::jar`n")
            [void]$streams.Append("  - groupId: `"$g`"`n    artifactId: `"$id`"`n    version: `"$v`"`n")
        } elseif ($m.Name -eq 'module.xml') {
            $xml = [IO.File]::ReadAllText($m.File)
            foreach ($x in $catalog.artifacts) { $g, $id, $v = $x.coordinate -split ':'; $xml = $xml.Replace("<resource-root path=`"$($x.file)`"/>", "<artifact name=`"`${${g}:$id}`"/>") }
            $name = (Split-Path -Parent (Split-Path -Parent $m.Path)).Replace('\', '.')
            $pack["packages/$name/pm/wildfly/module/$layer$($m.Path)"] = $xml
        }
    }
    $pack['resources/wildfly/artifact-versions.properties'] = $versions.ToString()
    $packFile = New-Archive (Join-Path $zips 'pack.zip') $pack
    $manifest = 'r/maven-repository/org/jboss/eap/channels/eap-8.1/1.9.0.GA-redhat-00005/eap-8.1-1.9.0.GA-redhat-00005-manifest.yaml'
    $repo[$manifest] = $streams.ToString()
    $noPack = New-Archive (Join-Path $zips 'no-pack.zip') $repo
    $repo['r/maven-repository/org/jboss/eap/wildfly-ee-galleon-pack/8.1.9.GA-redhat-00001/wildfly-ee-galleon-pack-8.1.9.GA-redhat-00001.zip'] = [IO.File]::ReadAllBytes($packFile)
    $maven = New-Archive (Join-Path $zips 'jboss-eap-8.1.9-maven-repository.zip') $repo
    $manager = New-Archive (Join-Path $zips 'jboss-eap-8.1.9-installation-manager.zip') ([ordered]@{ 'jboss-eap-8.1.9-installation-manager/bin/installation-manager.sh' = '#!/bin/sh'; 'jboss-eap-8.1.9-installation-manager/lib/none.jar' = $boot })
    $lost = [ordered]@{}; foreach ($k in $repo.Keys) { if ($k -notlike '*/jastow-*') { $lost[$k] = $repo[$k] } }
    $lostZip = New-Archive (Join-Path $zips 'no-jastow.zip') $lost
    $cut = Join-Path $zips 'cut.zip'; $b = [IO.File]::ReadAllBytes($server); [IO.File]::WriteAllBytes($cut, [byte[]]$b[0..([int]($b.Length * 0.6))])

    # --- 正しい組合せ ---
    $war = Join-Path $wars 'main.war'; $work = Join-Path $WorkRoot '作業 (zip&class) 100%'
    $zipRun = Begin @{ War = $war; Mode = 'Zip'; OldZip = $server; NewZip = $maven; NewManagerZip = $manager; WorkDir = $work } $bare
    $refRun = Begin @{ War = $war; WorkDir = (Join-Path $WorkRoot 'work-ref') } $ToolRoot
    $r = Wait-Audit $zipRun; $b = Wait-Audit $refRun; $d = $r.Data
    Add-Case 'I-run' 'Base64 の JAR が無いツールで、3 つの zip だけを使って両版を測定できる' "$($b.Exit)/完了,完了" "$($r.Exit)/$((Get-Lane $d 'old').status),$((Get-Lane $d 'new').status)" $(if ($r.Info) { $r.Info.json } else { $r.Text })
    Add-Case 'I-version' 'zip の中身から版を判定する' '8.1.0,8.1.9' "$((Get-Lane $d 'old').eapVersion),$((Get-Lane $d 'new').eapVersion)"
    $outside = @(foreach ($l in 'old', 'new') { foreach ($c in (Get-Lane $d $l).engine.classes) { if ($c.ContainsKey('jar') -and -not $c.jar.StartsWith((Join-Path $work 'eap'), 'OrdinalIgnoreCase')) { $c.jar } } })
    Add-Case 'I-jars' '翻訳器・ECJ などは、zip から取り出したものだけを読み込む' '2.2.8.Final,2.2.10.Final/0' "$((Get-Lane $d 'old').engine.jastowVersion),$((Get-Lane $d 'new').engine.jastowVersion)/$($outside.Count)" ($outside -join ' ; ')
    Add-Case 'I-no-base64' 'Base64 を復元しない' $false (Test-Path -LiteralPath (Join-Path $work 'engine'))
    foreach ($x in @(@('old', 'refOld'), @('new', 'refNew'))) {
        $ng = @(foreach ($u in (Get-Lane $d $x[0]).units) { $v = Get-Unit $b.Data $x[1] $u.key; if ($u.state -ne $v.state -or (@($u.classes | ForEach-Object { $_.sha256 }) -join ',') -ne (@($v.classes | ForEach-Object { $_.sha256 }) -join ',')) { $u.key } })
        Add-Case "I-same-$($x[0])" "同じ JAR なら、base64 モードと class が SHA-256 まで一致する（$((Get-Lane $d $x[0]).units.Count) 件）" '' ($ng -join ',') $r.Info.json
    }
    $again = Wait-Audit (Begin @{ War = (Join-Path $wars 'patterns.war'); OldZip = $server; NewZip = $manager; NewManagerZip = $maven; WorkDir = $work } $bare)
    Add-Case 'I-auto' '測定方式を指定しなくても zip を渡せば zip モードになり、新版の 2 つの zip は順序が逆でもよい' '完了,完了' "$((Get-Lane $again.Data 'old').status),$((Get-Lane $again.Data 'new').status)" $again.Text
    Add-Case 'I-cache' '同じ zip は、前に展開したものを使う' 2 @(Get-ChildItem -LiteralPath (Join-Path $work 'eap') -Directory).Count

    # --- 足りない・壊れている・版が違う zip ---
    $check = { param([hashtable]$More) $a = @{ War = $war; Java = $JdkHome; WorkDir = $work; CheckOnly = $true; TrustWar = $true }; foreach ($k in $More.Keys) { $a[$k] = $More[$k] }; Wait-Audit (Start-Audit $a $bare) }
    foreach ($x in @(
            @('none', 'zip モードを選んだが、zip の指定がない', @{ Mode = 'Zip' }, '*EAP の zip が指定されていない*'),
            @('cut', '途中で切れた zip', @{ OldZip = $cut }, '*cut.zip を zip として読めない*ダウンロードが途中で切れている*'),
            @('missing', '存在しない zip', @{ OldZip = (Join-Path $zips 'x.zip') }, '*zip が見つからない*x.zip*'),
            @('kind', 'EAP でも Maven リポジトリでもない zip', @{ OldZip = $manager }, '*installation-manager.zip は EAP 本体でも Maven リポジトリでもない*'),
            @('swap', '8.1.9 の zip を 8.1.0 の欄に指定', @{ OldZip = $maven }, '*この欄は 8.1.0 用だが、検出した版は 8.1.9*'),
            @('swap-new', '8.1.0 の zip を 8.1.9 の欄に指定', @{ NewZip = $server }, '*この欄は 8.1.9 用だが、検出した版は 8.1.0*'),
            @('jar', 'Jastow の JAR が入っていない Maven リポジトリ', @{ NewZip = $lostZip }, '*必要な JAR が zip の中にない: io.undertow.jastow:jastow*'),
            @('no-pack', 'モジュール定義が入っていない Maven リポジトリ', @{ NewZip = $noPack }, '*Galleon 機能パック*見つからない*8.1.0 の本体の zip も指定すると*'))) {
        $c = & $check $x[2]
        Add-Case "I-bad-$($x[0])" "測れない指定では理由を示す: $($x[1])" $true ($c.Text -like $x[3]) $c.Text
    }
    $c = Wait-Audit (Begin @{ War = (Join-Path $wars 'patterns.war'); OldZip = $server; NewZip = $noPack; WorkDir = $work } $bare)
    $p = Get-Lane $c.Data 'new'
    Add-Case 'I-no-pack' 'モジュール定義が無い Maven リポジトリでも、8.1.0 の本体の zip があれば、その定義に 8.1.9 の JAR を当てはめて測れる' '完了/2.2.10.Final' "$($p.status)/$($p.engine.jastowVersion)" $c.Text

    if ($OldZip -or $NewZip) {
        $a = @{ War = $war; Mode = 'Zip'; WorkDir = (Join-Path $WorkRoot 'work-real') }
        if ($OldZip) { $a.OldZip = $OldZip }; if ($NewZip) { $a.NewZip = $NewZip }; if ($NewManagerZip) { $a.NewManagerZip = $NewManagerZip }
        $c = Wait-Audit (Begin $a $bare)
        foreach ($x in @(@('old', $OldZip, 'refOld'), @('new', $NewZip, 'refNew'))) {
            if (-not $x[1]) { continue }
            $m = Compare-Lane $c.Data $x[0] $b.Data $x[2]
            Add-Case "I-real-$($x[0])" "渡された zip で測定でき、base64 モードと値が一致する（$(Split-Path -Leaf $x[1])、$($m.Count) 件）" "完了/$($m.Measured)/" "$((Get-Lane $c.Data $x[0]).status)/$($m.Same)/$(@($m.Differ) -join ' ; ')" $c.Text
        }
    } else { Add-Skipped 'I-real' '本物の EAP の zip を使う試験' 'zip がない。再現: tests\Test-Modes.ps1 -Part Zip -JdkHome <JDK21> -WorkRoot <作業場所> -OldZip <jboss-eap-8.1.0.zip> -NewZip <maven-repository.zip> -NewManagerZip <installation-manager.zip>。期待: 測定でき、base64 モードと値が一致する' }
}
Complete-TestGroup
