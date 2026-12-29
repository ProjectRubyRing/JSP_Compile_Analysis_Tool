# 検証専用: 代用品（公開物だけ）から、EAP 本体の zip と、Maven リポジトリの zip、installation-manager の zip と同じ並びの zip を作る
import os,re,sys,zipfile
sys.path.insert(0,sys.argv[1]); import stand_in as S
dist,pub,out,ee,core=sys.argv[2:7]
os.makedirs(out,exist_ok=True)
d=S.load_dist(dist); old=S.make(d,pub,'old'); new=S.make(d,pub,'new')
def zipit(name,items):
    with zipfile.ZipFile(os.path.join(out,name),'w',zipfile.ZIP_DEFLATED,compresslevel=1) as z:
        for k,v in items.items(): z.writestr(k,v)
    print(name,os.path.getsize(os.path.join(out,name))//1000000,'MB')
zipit('jboss-eap-8.1.0.zip',{'jboss-eap-8.1/'+k:v for k,v in old.items()})
jars={os.path.basename(k):v for k,v in new.items() if k.endswith('.jar')}
man=new['.installation/manifest.yaml'].decode()
st={a:(g,v) for g,a,v in re.findall(r'groupId: "([^"]+)"\s+artifactId: "([^"]+)"\s+version: "([^"]+)"',man)}
R='jboss-eap-8.1.9.GA-maven-repository/maven-repository/'
repo={}; left=[]
for n,b in jars.items():
    for a,(g,v) in st.items():
        if n.startswith(a+'-'+v) and re.fullmatch(r'(-[\w-]+)?\.jar',n[len(a+'-'+v):]): repo[R+'%s/%s/%s/%s'%(g.replace('.','/'),a,v,n)]=b; break
    else: left.append(n)
repo[R+'org/jboss/modules/jboss-modules/2.1.6.Final/jboss-modules-2.1.6.Final.jar']=new['jboss-modules.jar']
print('no gav',left[:5],len(left))
for f,ga,v in ((ee,'org/jboss/eap/wildfly-ee-galleon-pack','8.1.9.GA-redhat-00003'),(core,'org/wildfly/core/wildfly-core-galleon-pack','27.1.9.Final-redhat-00001')):
    repo[R+'%s/%s/%s-%s.zip'%(ga,v,ga.split('/')[-1],v)]=open(f,'rb').read()
nopack=dict((k,v) for k,v in repo.items() if not k.endswith('.zip'))
M=R+'org/jboss/eap/channels/eap-8.1/1.9.0.GA-redhat-00005/eap-8.1-1.9.0.GA-redhat-00005-manifest.yaml'
repo[M]=man.encode(); nopack[M]=man.encode()
zipit('jboss-eap-8.1.9-maven-repository.zip',repo)
zipit('no-pack-maven-repository.zip',nopack)
zipit('jboss-eap-8.1.9-installation-manager.zip',{'jboss-eap-8.1.9-installation-manager/'+k:v for k,v in {'bin/jboss-eap-installation-manager.sh':b'#!/bin/sh\n','jboss-modules.jar':new['jboss-modules.jar'],'modules/system/layers/base/org/jboss/modules/main/module.xml':b'<module xmlns="urn:jboss:module:1.9" name="org.jboss.modules"/>'}.items()})
