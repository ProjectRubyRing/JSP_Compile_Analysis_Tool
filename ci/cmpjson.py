# 直す前後の result.json を、時刻・パス・時間を除いて比べる
import json,sys,glob,re
TXT=('reason','note','basis','stage','kind','resolution','detail','message','advice','conditions','refConditions','priorityLabel','refPriorityLabel','refReason','jastowVersion','ecjVersion','undertowVersion','maxMoved','warnings','evidence','notes','phase','lineBasis','statusReason','unconfirmed','modeReasons','problems') if '--num' in sys.argv else ()
def load(n):
    f=sorted(glob.glob('D:/v/out/%s/*/data/result.json'%n))[-1]
    t=open(f,encoding='utf-8-sig').read()
    t=re.sub(r'\d{8}[-_]\d{6}(-[0-9a-f]{6})?','<RUN>',t); t=re.sub(r'@[0-9a-f]{5,8}\b','@H',t); t=t.replace('v\\\\base\\\\','v\\\\T\\\\').replace('v\\\\work\\\\','v\\\\T\\\\').replace('work-base','work-T').replace('work-work','work-T').replace(n,'<N>')
    return json.loads(t)
def walk(a,b,p,out):
    if type(a)!=type(b): out.append((p,a,b)); return
    if isinstance(a,dict):
        for k in list(dict.fromkeys(list(a)+list(b))):
            if k in('startedAt','finishedAt','elapsedSeconds','seconds','elapsed','durationMs','millis','cpu','ms','file','maxMemory')+TXT: continue
            if k not in a or k not in b: out.append((p+'/'+k,a.get(k,'<なし>'),b.get(k,'<なし>'))); continue
            walk(a[k],b[k],p+'/'+k,out)
    elif isinstance(a,list) and a and b and all(isinstance(x,dict) and 'key' in x for x in a+b):
        A={x['key']:x for x in a}; B={x['key']:x for x in b}
        for k in sorted(set(A)|set(B)):
            if k not in A or k not in B: out.append((p+'{'+k+'}',k in A,k in B)); continue
            walk(A[k],B[k],p+'{'+k+'}',out)
    elif isinstance(a,list):
        if len(a)!=len(b): out.append((p+'#',len(a),len(b)))
        for i,(x,y) in enumerate(zip(a,b)): walk(x,y,p+'[%d]'%i,out)
    elif a!=b: out.append((p,a,b))
o=[]; walk(load(sys.argv[1]),load(sys.argv[2]),'',o)
print(sys.argv[1],sys.argv[2],'違い',len(o))
from collections import Counter
print(ascii(Counter(re.sub(r'\{[^}]*\}','{}',re.sub(r'\[\d+\]','[]',x[0])) for x in o).most_common(12)))
for x in o[:int(sys.argv[3]) if len(sys.argv)>3 and sys.argv[3].isdigit() else 6]: print('  ',ascii(x[0]),'|',ascii(x[1])[:150],'|',ascii(x[2])[:150])
