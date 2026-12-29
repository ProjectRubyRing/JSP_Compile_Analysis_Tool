# 検証専用: 公開されている WildFly の配布物と、同梱の公開版 JAR から、EAP と同じ構成の代用品を作る。製品のファイルは使わない。
import base64, io, os, re, sys, zipfile, hashlib, shutil
MB = 'modules/system/layers/base/'

def b64(path):
    with open(path, 'rb') as f: return base64.b64decode(f.read())

def with_manifest(data, changes):
    """JAR のマニフェストの値だけを差し替える"""
    src = zipfile.ZipFile(io.BytesIO(data)); out = io.BytesIO()
    with zipfile.ZipFile(out, 'w', zipfile.ZIP_DEFLATED) as z:
        for i in src.infolist():
            if re.match(r'META-INF/[^/]+\.(SF|RSA|DSA|EC)$', i.filename): continue   # 中身を変えるので署名は外す
            b = src.read(i)
            if i.filename == 'META-INF/MANIFEST.MF':
                t = b.decode('utf-8').replace('\r\n', '\n')
                for k, v in changes.items():
                    t, n = re.subn('(?m)^' + re.escape(k) + ': .*(\n .*)*$', k + ': ' + v, t)
                    if not n: t = t.replace('\n', '\n' + k + ': ' + v + '\n', 1)
                b = t.replace('\n', '\r\n').encode('utf-8')
            z.writestr(i, b)
    return out.getvalue()

def jastow(data, old, new):
    """Jastow が自分の版として返す文字列（Version.class の定数）も、代用品の版に合わせる"""
    src = zipfile.ZipFile(io.BytesIO(data)); out = io.BytesIO(); n = 0
    a = b'\x01' + len(old).to_bytes(2, 'big') + old.encode(); b = b'\x01' + len(new).to_bytes(2, 'big') + new.encode()
    with zipfile.ZipFile(out, 'w', zipfile.ZIP_DEFLATED) as z:
        for i in src.infolist():
            t = src.read(i)
            if i.filename.endswith('Version.class') and a in t: t = t.replace(a, b); n += 1
            z.writestr(i, t)
    assert n == 1, n
    return with_manifest(out.getvalue(), {'Implementation-Version': new})

def load_dist(path):
    z = zipfile.ZipFile(path); d = {}
    for i in z.infolist():
        if i.is_dir(): continue
        rel = i.filename.split('/', 1)[1]
        if rel.startswith(('modules/', '.installation/')) or rel in ('jboss-modules.jar', 'LICENSE.txt'): d[rel] = z.read(i)
    return d

def make(dist, pub, side):
    """dist のファイル一覧をもとに、旧（8.1.0）・新（8.1.9）の代用品のファイル一覧を返す"""
    d = dict(dist); man = d['.installation/manifest.yaml'].decode('utf-8')
    def swap(module, prefix, group, artifact, data, version):
        nonlocal man
        folder = MB + module + '/main/'
        old = [k for k in d if k.startswith(folder) and os.path.basename(k).startswith(prefix + '-') and k.endswith('.jar')]
        assert len(old) == 1, (module, old)
        name = '%s-%s.jar' % (artifact, version)
        x = folder + 'module.xml'
        d[x] = d[x].replace(os.path.basename(old[0]).encode(), name.encode()); del d[old[0]]; d[folder + name] = data
        man, n = re.subn(r'(groupId: "%s"\s+artifactId: "%s"\s+version: )"[^"]+"' % (re.escape(group), re.escape(artifact)), r'\g<1>"%s"' % version, man)
        assert n == 1, (group, artifact, n)
    p = os.path.join(pub, 'eap-8.1.0' if side == 'old' else 'eap-8.1.9', 'modules'); c = os.path.join(pub, 'common', 'modules')
    f = lambda base, m, n: b64(os.path.join(base, *m.split('/'), 'main', n + '.jar.b64'))
    ecj = with_manifest(f(c, 'org/eclipse/jdt/ecj', 'ecj-3.33.0'), {'Implementation-Version': '3.33.0.redhat-00001'})
    swap('org/eclipse/jdt/ecj', 'ecj', 'org.eclipse.jdt', 'ecj', ecj, '3.33.0.redhat-00001')
    if side == 'old':
        swap('io/undertow/jsp', 'jastow', 'io.undertow.jastow', 'jastow', jastow(f(p, 'io/undertow/jsp', 'jastow-2.2.8.Final'), '2.2.8.Final', '2.2.8.Final-redhat-00001'), '2.2.8.Final-redhat-00001')
        label, ch = '8.1.0.GA', '1.0.0.GA-redhat-00012'; text = '8.1'
    else:
        swap('io/undertow/jsp', 'jastow', 'io.undertow.jastow', 'jastow', jastow(f(p, 'io/undertow/jsp', 'jastow-2.2.10.Final'), '2.2.10.Final', '2.2.9.SP1-redhat-00001'), '2.2.9.SP1-redhat-00001')
        for m, a, g, v in (('io/undertow/core', 'undertow-core', 'io.undertow', '2.3.26.Final'), ('io/undertow/servlet', 'undertow-servlet', 'io.undertow', '2.3.26.Final'),
                           ('jakarta/el/api', 'jboss-el-api_5.0_spec', 'org.jboss.spec.jakarta.el', '4.0.2.Final'), ('org/jboss/logging', 'jboss-logging', 'org.jboss.logging', '3.6.3.Final')):
            swap(m, a, g, a, f(p, m, a + '-' + v), v)
        label, ch = '8.1.9.GA', '1.9.0.GA-redhat-00005'; text = '8.1 Update 9.0'
    d['.installation/manifest.yaml'] = man.encode('utf-8')
    for k in [k for k in d if k.startswith(MB + 'org/jboss/as/product/main/') and k.endswith('.jar')]: d[k] = with_manifest(d[k], {'JBoss-Product-Release-Version': label, 'JBoss-Product-Release-Name': 'JBoss EAP (stand-in)'})
    d['.installation/manifest_version.yaml'] = ('---\nschemaVersion: "1.0.0"\nmanifests:\n- id: "org.jboss.eap.channels:eap-8.1"\n  version: "%s"\n  description: "Red Hat JBoss Enterprise Application Platform %s"\n' % (ch, text if side != 'old' else '8.1.0')).encode()
    d['version.txt'] = ('Red Hat JBoss Enterprise Application Platform - Version %s\n' % text).encode()
    return d

def write_home(files, folder):
    if os.path.isdir(folder): shutil.rmtree(folder)
    for k, v in files.items():
        p = os.path.join(folder, *k.split('/')); os.makedirs(os.path.dirname(p), exist_ok=True)
        with open(p, 'wb') as o: o.write(v)

if __name__ == '__main__':
    dist, pub, out = sys.argv[1:4]
    d = load_dist(dist)
    for side, name in (('old', 'eap-8.1.0'), ('new', 'eap-8.1.9')):
        write_home(make(d, pub, side), os.path.join(out, name)); print('stand-in:', os.path.join(out, name))
