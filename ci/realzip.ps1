# 検証専用: WildFly の配布物と機能パックから作った zip（製品と同じ並び、同じ規模）で zip モードを試し、同じ中身の EAP_HOME での測定と比べる
param($Tool, $Out, $Jdk, $Zips, $OldHome, $NewHome, $Wars)
$ErrorActionPreference = 'Continue'
New-Item -ItemType Directory -Force $Out | Out-Null
function Go($name, $more) {
    $a = @('-NoProfile', '-File', "$Tool\JspAudit.ps1", '-Cli', '-War', "$Wars\main.war", '-TrustWar', '-Java', $Jdk, '-OutDir', "$Out\out-$name", '-WorkDir', "$Out\work", '-PassThruJson') + $more
    $t = Get-Date
    $text = & powershell.exe @a 2>&1 | Out-String
    "== $name exit $LASTEXITCODE $([int]((Get-Date) - $t).TotalSeconds) s"
    $text | Out-File "$Out\$name.txt" -Encoding utf8
    ($text -split "`n" | Select-Object -First 45) -join "`n"
}
Go 'zip1' @('-OldZip', "$Zips\jboss-eap-8.1.0.zip", '-NewZip', "$Zips\jboss-eap-8.1.9-maven-repository.zip", '-NewManagerZip', "$Zips\jboss-eap-8.1.9-installation-manager.zip")
Go 'zip2' @('-Mode', 'Zip', '-OldZip', "$Zips\jboss-eap-8.1.0.zip", '-NewZip', "$Zips\jboss-eap-8.1.9-maven-repository.zip", '-NewManagerZip', "$Zips\jboss-eap-8.1.9-installation-manager.zip")
Go 'nopack' @('-OldZip', "$Zips\jboss-eap-8.1.0.zip", '-NewZip', "$Zips\no-pack-maven-repository.zip")
Go 'est' @('-Mode', 'Estimate')
Go 'home' @('-OldHome', $OldHome, '-NewHome', $NewHome)
Get-ChildItem "$Out\work" | ForEach-Object { $_.Name }
Remove-Item "$Out\work" -Recurse -Force
