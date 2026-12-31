import sys,zipfile,random
OUT=sys.argv[1]
z=zipfile.ZipFile(OUT+'/long.war','w',zipfile.ZIP_DEFLATED)
z.writestr('WEB-INF/web.xml','<web-app xmlns="https://jakarta.ee/xml/ns/jakartaee" version="6.0"/>')
P='<%@ page contentType="text/html; charset=UTF-8" pageEncoding="UTF-8" %>\n'
z.writestr('index.jsp',P+'<p>短い</p>')
z.writestr('業務管理/受注処理/受注明細照会画面一覧.jsp',P+'<p>日本語</p>\n'*300)
z.writestr('業務管理/受注処理/受注明細照会画面/帳票出力管理/月次集計処理/営業所別売上一覧/営業所別売上明細一覧表示画面.jsp',P+'<p>長い</p>\n'*300)
z.close()
random.seed(7); src=zipfile.ZipFile(OUT+'/main.war'); z=zipfile.ZipFile(OUT+'/mid.war','w',zipfile.ZIP_DEFLATED)
for i in src.infolist():
    if i.filename.startswith(('WEB-INF/lib/','WEB-INF/classes/')): z.writestr(i.filename,src.read(i.filename))
z.writestr('WEB-INF/web.xml','<web-app xmlns="https://jakarta.ee/xml/ns/jakartaee" version="6.0"/>')
z.writestr('WEB-INF/inc/header.jspf','<%@ page pageEncoding="UTF-8" %>\n'+''.join('<div class="h%d">共通ヘッダー 項目 %d</div>\n'%(k,k) for k in range(150)))
P='<%@ page pageEncoding="UTF-8" contentType="text/html; charset=UTF-8" %>\n<%@ taglib prefix="c" uri="jakarta.tags.core" %>\n<%@ include file="/WEB-INF/inc/header.jspf" %>\n'
for p in range(60):
    b=[P]; lines=random.choice([200,500,900,1500,2500]); tags=random.choice([10,40,80,150,240])
    for k in range(lines):
        b.append('<tr><td class="cell%d">明細行 %d の内容です</td><td>%s</td></tr>\n'%(k%17,k,'x'*(k%40)))
        if k%max(1,lines//tags)==0: b.append('<c:if test="${param.a%d == \'%d\'}">条件 %d</c:if>\n'%(k,k,k))
    z.writestr('app/m%02d/page%03d.jsp'%(p%20,p),''.join(b))
z.close()

z=zipfile.ZipFile(OUT+'/long2.war','w',zipfile.ZIP_DEFLATED)
z.writestr('WEB-INF/web.xml','<web-app xmlns="https://jakarta.ee/xml/ns/jakartaee" version="6.0"/>')
P='<%@ page contentType="text/html; charset=UTF-8" pageEncoding="UTF-8" %>\n'
z.writestr('index.jsp',P+'<p>短い</p>')
z.writestr('業務管理/受注処理/受注明細照会画面一覧.jsp',P+'<p>日本語</p>\n'*300)
z.writestr('業務管理/受注処理/受注明細照会画面/帳票出力管理/月次集計処理/営業所別売上一覧/営業所別売上明細一覧表示画面/地域別商品別担当者別売上実績照会画面.jsp',P+'<p>長い</p>\n'*300)
z.close()

z=zipfile.ZipFile(OUT+'/long3.war','w',zipfile.ZIP_DEFLATED)
z.writestr('WEB-INF/web.xml','<web-app xmlns="https://jakarta.ee/xml/ns/jakartaee" version="6.0"/>')
P='<%@ page contentType="text/html; charset=UTF-8" pageEncoding="UTF-8" %>\n'
z.writestr('index.jsp',P+'<p>短い</p>')
z.writestr('app/order-management/monthly-sales-report-by-office/sales-detail-by-product-and-person/sales-detail-list-by-region-and-customer.jsp',P+'<p>長い</p>\n'*300)
z.close()
