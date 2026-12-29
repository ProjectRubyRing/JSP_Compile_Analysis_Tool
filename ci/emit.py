# 検証専用: 結果を ASCII だけのログ行にして出す（成果物のダウンロードができない環境で読むため）
import base64, glob, io, json, os, sys, tarfile
kind, path = sys.argv[1], sys.argv[2]
if kind == 'cases':
    for f in sorted(glob.glob(os.path.join(path, '*.json'))):
        d = json.load(open(f, encoding='utf-8-sig'))
        print('GROUP ' + json.dumps({k: d[k] for k in ('group', 'seconds', 'passed', 'failed', 'skipped')}))
        for c in d['cases']:
            if c['result'] != '\u5408\u683c': print('NG ' + json.dumps(c))
    for f in sorted(glob.glob(os.path.join(path, '*.err'))):
        t = open(f, encoding='cp932', errors='replace').read()
        if t.strip(): print('ERR ' + os.path.basename(f) + ' ' + json.dumps(t[:3000]))
else:
    b = io.BytesIO()
    with tarfile.open(fileobj=b, mode='w:xz') as t:
        for r in sys.argv[2:]: t.add(r, arcname=os.path.basename(r.rstrip('/\\')))
    s = base64.b64encode(b.getvalue()).decode(); print('TAR-BEGIN', len(s))
    for i in range(0, len(s), 4000): print('T:' + s[i:i + 4000])
    print('TAR-END')
