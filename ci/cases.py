import sys,zipfile
OUT=sys.argv[1]

W='<?xml version="1.0" encoding="UTF-8"?><web-app xmlns="https://jakarta.ee/xml/ns/jakartaee" version="6.0">%s</web-app>'
P='<%@ page pageEncoding="UTF-8" contentType="text/html; charset=UTF-8" %>\n<%@ taglib prefix="c" uri="http://java.sun.com/jsp/jstl/core" %>\n'
def tags(n): return ''.join('<c:if test="${param.a%d == \'%d\'}">x%d</c:if>'%(k,k,k) for k in range(n))
def itags(n): return ''.join('<c:if test="${param.a%d == \'%d\'}"><%%= request.getMethod() %%></c:if>\n'%(k,k) for k in range(n))
def text(n): return ''.join('<tr><td>明細 %d 行目</td></tr>\n'%k for k in range(n))
def war(name,files,xml=''):
    z=zipfile.ZipFile(OUT+'/%s.war'%name,'w',zipfile.ZIP_DEFLATED); z.writestr('WEB-INF/web.xml',W%xml)
    for k,v in files.items(): z.writestr(k,v)
    z.close()
small={'index.jsp':P+text(20),'menu/top.jsp':P+text(300)+tags(10),'order/list.jsp':P+text(900)+tags(40)}
war('case_all',dict(small,**{'order/detail.jsp':P+text(2500)+itags(230),'report/monthly.jsp':P+text(9500),'customer/edit.jsp':P+text(3500)+itags(250)}))
war('case_none',dict(small,**{'order/matrix.jsp':P+itags(420),'order/entry.jsp':P+itags(400)+text(200)}))
war('case_ok',small)
big=''.join('<c:if test="${param.s == \'%d\'}">'%k+''.join('項目名 %d-%d ${a}'%(k,i) for i in range(1300))+'</c:if>' for k in range(7))
war('case_break',dict(small,**{'report/monthly.jsp':P+text(9500),'report/labels.jsp':P+big}))
war('case_mix',dict(small,**{'report/monthly.jsp':P+text(9500),'order/matrix.jsp':P+itags(420),'bad/syntax.jsp':P+'<% int a = ; %>','servlet/view.page':P+text(9500),'twice/view.jsp':P+text(9600)}),
 '<servlet><servlet-name>v</servlet-name><jsp-file>/servlet/view.page</jsp-file></servlet><servlet-mapping><servlet-name>v</servlet-name><url-pattern>/v</url-pattern></servlet-mapping><servlet><servlet-name>w</servlet-name><jsp-file>/twice/view.jsp</jsp-file></servlet><servlet-mapping><servlet-name>w</servlet-name><url-pattern>/w</url-pattern></servlet-mapping>')
import zipfile,random,sys
n=240; out=sys.argv[1]+'/large.war'; random.seed(7)
src=zipfile.ZipFile(''+sys.argv[1]+'/main.war')
z=zipfile.ZipFile(out,'w',zipfile.ZIP_DEFLATED)
for i in src.infolist():
    if i.filename.startswith('WEB-INF/lib/') or i.filename.startswith('WEB-INF/classes/'): z.writestr(i.filename,src.read(i.filename))
z.writestr('WEB-INF/web.xml','<?xml version="1.0" encoding="UTF-8"?><web-app xmlns="https://jakarta.ee/xml/ns/jakartaee" version="6.0"/>')
z.writestr('WEB-INF/inc/header.jspf','<%@ page pageEncoding="UTF-8" %>\n'+''.join('<div class="h%d">共通ヘッダー 項目 %d</div>\n'%(k,k) for k in range(150)))
P='<%@ page pageEncoding="UTF-8" contentType="text/html; charset=UTF-8" %>\n<%@ taglib prefix="c" uri="jakarta.tags.core" %>\n<%@ include file="/WEB-INF/inc/header.jspf" %>\n'
for p in range(n):
    b=[P]
    lines=random.choice([200,500,900,1500,2500]); tags=random.choice([10,40,80,150,240])
    for k in range(lines):
        b.append('<tr><td class="cell%d">明細行 %d の内容です</td><td>%s</td></tr>\n'%(k%17,k,'x'*(k%40)))
        if k%max(1,lines//tags)==0 and tags>0:
            b.append('<c:if test="${param.a%d == \'%d\'}">条件 %d</c:if>\n'%(k,k,k))
    z.writestr('app/m%02d/page%03d.jsp'%(p%20,p),''.join(b))
z.close()
