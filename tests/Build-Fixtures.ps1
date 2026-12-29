# 試験でのみ使用する ZIP とタグの class を作る。測定や配布 ZIP 作成からは呼び出さない。
param([string]$JdkHome = $env:JAVA_HOME, [switch]$Offline)
Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$root = Split-Path -Parent $PSScriptRoot
$cache = Join-Path $root 'build\cache'
$zips = Join-Path $cache 'fixtures'
[void][IO.Directory]::CreateDirectory($zips)
$lock = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'fixtures\dependencies.json') -Raw -Encoding UTF8 | ConvertFrom-Json

function Invoke-Tool([string]$Exe, [string[]]$Arguments) {
    # Windows PowerShell 5.1 は標準エラーの 1 行目を例外として扱うことがあるため、終了コードだけで判定する
    $old = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try { $output = & $Exe @Arguments 2>&1 | ForEach-Object { "$_" } } finally { $ErrorActionPreference = $old }
    if ($LASTEXITCODE -ne 0) { throw ("{0} が失敗しました (exit {1})`n{2}" -f (Split-Path -Leaf $Exe), $LASTEXITCODE, ($output -join "`n")) }
}

function Get-Artifact($a) {
    $name = '{0}-{1}.jar' -f $a.artifactId, $a.version
    $file = Join-Path $cache $name
    if (-not (Test-Path -LiteralPath $file)) {
        if ($Offline) { throw "オフライン指定ですが、キャッシュに $name がありません" }
        $url = '{0}{1}/{2}/{3}/{4}' -f $lock.repository, ($a.groupId -replace '\.', '/'), $a.artifactId, $a.version, $name
        Write-Host "  取得: $url"
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        $part = "$file.$([guid]::NewGuid().ToString('N')).part"
        $client = New-Object System.Net.WebClient
        try {
            $client.DownloadFile($url, $part)
            if ((Get-FileHash -LiteralPath $part -Algorithm SHA256).Hash -ne $a.sha256) { throw "取得した $name の SHA-256 が一致しません。" }
            [IO.File]::Move($part, $file)
        } finally {
            $client.Dispose()
            if (Test-Path -LiteralPath $part) { [IO.File]::Delete($part) }
        }
    }
    $actual = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actual -ne $a.sha256) { throw "SHA-256 が一致しません: $name`n  期待 $($a.sha256)`n  実際 $actual" }
    return $file
}

function New-ModuleXml([string]$Name, [string[]]$Jars) {
    $b = New-Object System.Text.StringBuilder
    [void]$b.AppendLine('<?xml version="1.0" encoding="UTF-8"?>')
    [void]$b.AppendLine('<module xmlns="urn:jboss:module:1.9" name="' + $Name + '">')
    [void]$b.AppendLine('    <resources>')
    foreach ($j in $Jars) { [void]$b.AppendLine('        <resource-root path="' + $j + '"/>') }
    [void]$b.AppendLine('    </resources>')
    $deps = @($lock.modules.$Name)
    if ($deps.Count -gt 0) {
        [void]$b.AppendLine('    <dependencies>')
        foreach ($d in $deps) {
            $p = $d -split '\+'
            $attr = ''
            if ($p -contains 'export') { $attr += ' export="true"' }
            if ($p -contains 'services') { $attr += ' services="import"' }
            [void]$b.AppendLine('        <module name="' + $p[0] + '"' + $attr + '/>')
        }
        [void]$b.AppendLine('    </dependencies>')
    }
    [void]$b.AppendLine('</module>')
    return $b.ToString()
}
$artifacts = foreach ($a in $lock.artifacts) {
    $file = Get-Artifact $a
    [pscustomobject]@{ Name = (Split-Path -Leaf $file); File = $file; Info = $a }
}
$cp = @($artifacts | Where-Object { $_.Info.module -in 'jakarta.servlet.api', 'jakarta.servlet.jsp.api' } | ForEach-Object { $_.File }) -join ';'
$classes = Join-Path $zips ('classes-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($classes)
try {
    $src = @(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'fixtures\java') -Recurse -Filter *.java | ForEach-Object { $_.FullName })
    Invoke-Tool (Join-Path $JdkHome 'bin\javac.exe') (@('--release','17','-proc:none','-encoding','UTF-8','-cp',$cp,'-d',$classes) + $src)
    Invoke-Tool (Join-Path $JdkHome 'bin\jar.exe') @('--create','--file',(Join-Path $zips 'test-classes.jar'),'--date=2026-01-01T00:00:00Z','-C',$classes,'.')
} finally { Remove-Item -LiteralPath $classes -Recurse -Force }

$boot = [IO.File]::ReadAllBytes(($artifacts | Where-Object { $_.Info.module -eq '*boot' }).File)
$utf8 = New-Object Text.UTF8Encoding($false)
function New-Archive([string]$Path, $Files) {
    $fs = [IO.File]::Open($Path, 'Create'); $z = New-Object IO.Compression.ZipArchive($fs, [IO.Compression.ZipArchiveMode]::Create)
    try { foreach ($k in $Files.Keys) { $s = $z.CreateEntry($k, [IO.Compression.CompressionLevel]::Fastest).Open(); $b = $Files[$k]; if ($b -is [string]) { $b = $utf8.GetBytes($b) }; $s.Write($b, 0, $b.Length); $s.Dispose() } } finally { $z.Dispose(); $fs.Dispose() }
    $Path
}
function Get-FixtureModule([string]$Profile) {
    $selected = $artifacts | Where-Object { $_.Info.profile -in 'common', $Profile -and $_.Info.module -ne '*boot' }
    foreach ($group in $selected | Group-Object { $_.Info.module }) {
        $dir = $group.Name.Replace('.', '/') + '/main/'
        foreach ($jar in $group.Group) {
            [pscustomobject]@{ Path = $dir + $jar.Name; Data = [IO.File]::ReadAllBytes($jar.File); Info = $jar.Info; Name = $jar.Name }
        }
        [pscustomobject]@{ Path = $dir + 'module.xml'; Data = (New-ModuleXml $group.Name @($group.Group.Name)); Info = $null; Name = 'module.xml' }
    }
}
$layer = 'modules/system/layers/base/'
$files = [ordered]@{ 'jboss-eap-8.1/version.txt' = "Red Hat JBoss Enterprise Application Platform - Version 8.1`n"; 'jboss-eap-8.1/jboss-modules.jar' = $boot; 'jboss-eap-8.1/bin/standalone.sh' = '#!/bin/sh' }
foreach ($m in Get-FixtureModule 'eap-8.1.0') { $files["jboss-eap-8.1/$layer$($m.Path)"] = $m.Data }
$server = New-Archive (Join-Path $zips 'jboss-eap-8.1.0.zip') $files

$pack = [ordered]@{ 'feature-pack.xml' = '<feature-pack xmlns="urn:jboss:galleon:feature-pack:3.0" location="org.jboss.eap:wildfly-ee-galleon-pack:8.1.9.GA-redhat-00001"/>' }
$repo = [ordered]@{ 'r/maven-repository/org/jboss/modules/jboss-modules/2.1.6.Final/jboss-modules-2.1.6.Final.jar' = $boot }
$versions = New-Object System.Text.StringBuilder("org.jboss.modules:jboss-modules=org.jboss.modules:jboss-modules:2.1.6.Final::jar`n")
$streams = New-Object System.Text.StringBuilder("---`nschemaVersion: `"1.0.0`"`nname: `"JBoss EAP 8.1 manifest`"`nstreams:`n")
foreach ($m in Get-FixtureModule 'eap-8.1.9') {
    if ($m.Info) {
        $g, $id, $v = $m.Info.groupId, $m.Info.artifactId, $m.Info.version
        $repo["r/maven-repository/$($g.Replace('.', '/'))/$id/$v/$($m.Name)"] = $m.Data
        [void]$versions.Append("${g}:$id=${g}:${id}:0.0.1::jar`n")
        [void]$streams.Append("  - groupId: `"$g`"`n    artifactId: `"$id`"`n    version: `"$v`"`n")
    } elseif ($m.Name -eq 'module.xml') {
        $xml = $m.Data
        foreach ($x in $artifacts) { $g, $id = $x.Info.groupId, $x.Info.artifactId; $xml = $xml.Replace("<resource-root path=`"$($x.Name)`"/>", "<artifact name=`"`${${g}:$id}`"/>") }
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
$cut = Join-Path $zips 'cut.zip'
Copy-Item -LiteralPath $server -Destination $cut -Force
$f = [IO.File]::OpenWrite($cut)
try { $f.SetLength([long]($f.Length * 0.6)) } finally { $f.Dispose() }
Write-Host "試験用のファイルを作成しました。$zips"
