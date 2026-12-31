# 検証専用: JAR を取得せずに動かせるよう、写した試験から zip モードが要る部分を外し、憶測モードに読み替える
import re,sys,glob,os
root=sys.argv[1]
def edit(p,fn):
    b=open(p,'rb').read(); bom=b[:3]==b'\xef\xbb\xbf'; t=b.decode('utf-8-sig').replace('\r\n','\n'); u=fn(t)
    open(p,'wb').write((b'\xef\xbb\xbf' if bom else b'')+u.replace('\n','\r\n').encode())
for p in glob.glob(root+'/tests/**/*.ps1',recursive=True)+glob.glob(root+'/tests/**/*.psm1',recursive=True):
    edit(p,lambda t:re.sub(r'CreateNoWindow = (\$?)true',r'CreateNoWindow = \1false',t))
if len(sys.argv)>2: sys.exit()
def passive(t):
    t=re.sub(r"(?m)^\$z = Wait-Audit \$measured\n.*\n","",t); return t.replace("$measured = ","$null = 0; #")
edit(root+'/tests/Test-Passive.ps1',passive)
def modes(t):
    i=t.index("    foreach ($w in 'main', 'patterns', 'steps') {"); j=t.index("    $d = $main.Data")
    return t[:i]+"    $main = Wait-Audit (Begin @{ War = (Join-Path $wars 'main.war'); WorkDir = $work; Mode = 'Estimate' } $ToolRoot)\n"+t[j:]
edit(root+'/tests/Test-Modes.ps1',modes)
def existing(t):
    t=t.replace("$zips = Get-FixtureZips","$zips = @{ Mode = 'Estimate' }")
    t=t.replace(r"'^r\d+\\b\d+\\'",r"'^r\d+\\(\w+\\)?b\d+\\'")
    return t.replace("lane_old\\scratch","lane_estOld\\scratch").replace("lane_new\\scratch","lane_estNew\\scratch")
edit(root+'/tests/Test-Existing.ps1',existing)
def trap(t):
    t=t.replace("$zips = Get-FixtureZips\n","").replace("OldZip = $zips.OldZip; NewZip = $zips.NewZip;","Mode = 'Estimate';")
    t=t.replace("foreach ($l in 'old', 'new')","foreach ($l in 'estOld', 'estNew')").replace("engine_old.log","engine_estOld.log").replace("Get-Lane $d 'old'","Get-Lane $d 'estOld'")
    return t.replace("$($again.OldLane.Status)/$($again.NewLane.Status)","$($again.RefOldLane.Status)/$($again.RefNewLane.Status)")
edit(root+'/tests/Test-Trap.ps1',trap)
def gui(t):
    t=re.sub(r"\$r = Drive '\u5b9f\u6e2c' @\{[^}]*\}","$r = Drive '\u5b9f\u6e2c' @{ Mode = '\u61b6\u6e2c\u30e2\u30fc\u30c9\uff08JDK \u3067\u63a8\u5b9a\uff09'; War = (Join-Path $in 'container.war') }",t)
    return t.replace("Get-Unit $r.Data 'old' '/a.jsp'","Get-Unit $r.Data 'estOld' '/a.jsp'")
edit(root+'/tests/Test-Gui.ps1',gui)
