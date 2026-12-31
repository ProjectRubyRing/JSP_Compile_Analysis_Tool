# 検証専用: 試験用の JAR を取得する。混雑（429）で断られたら、間を空けて続きから取る
param([string]$Jdk)
foreach ($i in 1..6) {
    powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File D:\v\work\tests\Build-Fixtures.ps1 -JdkHome $Jdk
    if (Test-Path D:\v\work\build\cache\fixtures\cut.zip) { "FIX ok $i"; break }
    Start-Sleep -Seconds (15 * $i)
}
