# 同梱している第三者ソフトウェア

公開版エンジンの JAR は、すべて Maven Central（https://repo1.maven.org/maven2/）から取得した無改変のファイルです。Base64 のテキスト（`*.jar.b64`）にして収めてあり、復元すると下の表の SHA-256 と一致します。JBoss EAP の製品バイナリは含みません。

| 構成 | Maven 座標 | 用途 | ライセンス | SHA-256 |
|---|---|---|---|---|
| eap-8.1.0 | io.undertow.jastow:jastow:2.2.8.Final | JSP → Java 翻訳器（Jastow） | Apache-2.0 | `1ec2c0469bde0173f3f7d992dc5d5e923bb7dcffc5ff0c40f66b1fec3ce8b280` |
| eap-8.1.9 | io.undertow.jastow:jastow:2.2.10.Final | JSP → Java 翻訳器（Jastow） | Apache-2.0 | `3167a36cedb463c8d0cfc3adb44fbadc8d4f1f741a8be65e51239cd763ad3466` |
| common | org.eclipse.jdt:ecj:3.33.0 | Java → class コンパイラ（ECJ） | EPL-2.0 | `f7686c4960cf70c2ebc5c500a73a8cfc04541b730c18f1c5c21329889b137f45` |
| eap-8.1.0 | io.undertow:undertow-core:2.3.18.Final | ServletContext の提供（HTTP ポートは開かない） | Apache-2.0 | `7dabc02f846910d72591055df33913959130262b1071477ef3f25db45058110e` |
| eap-8.1.0 | io.undertow:undertow-servlet:2.3.18.Final | ServletContext の提供 | Apache-2.0 | `fbb3b931020d729a5fbd23d8cc59202fba1cc9b902f6c38981acf78a7bf020bd` |
| eap-8.1.9 | io.undertow:undertow-core:2.3.26.Final | ServletContext の提供（HTTP ポートは開かない） | Apache-2.0 | `413ca425551016ea72db5196655cd661a501c7b892085d7a12e34ddfc2fc5f42` |
| eap-8.1.9 | io.undertow:undertow-servlet:2.3.26.Final | ServletContext の提供 | Apache-2.0 | `bf4d2119df38cca0ec933cf462d321ff107b386fcc4beb436bea08c07b3a2879` |
| eap-8.1.0 | org.jboss.spec.jakarta.el:jboss-el-api_5.0_spec:4.0.1.Final | EL API | EPL-2.0 OR GPL-2.0-with-classpath-exception | `1a0417f0ccb6f6d8c2bb5fb3c45225ea198c0f6e16b911cf32eda61b6d5fde70` |
| eap-8.1.9 | org.jboss.spec.jakarta.el:jboss-el-api_5.0_spec:4.0.2.Final | EL API | EPL-2.0 OR GPL-2.0-with-classpath-exception | `e49cb65af332f50acc681ae6c417c1087161da1dcb23d2f123fce8620a0ed412` |
| eap-8.1.0 | org.jboss.logging:jboss-logging:3.6.1.Final | ログ API | Apache-2.0 | `5e08a4b092dc85b337f0910a740571d8720cfa565fabd880a8caf94a657ca416` |
| eap-8.1.9 | org.jboss.logging:jboss-logging:3.6.3.Final | ログ API | Apache-2.0 | `7c12ee575508f81e22b1db9334b969d0ec54ef0fd1dcba24eeab1a44235fc366` |
| common | jakarta.servlet:jakarta.servlet-api:6.0.0 | Servlet API | EPL-2.0 OR GPL-2.0-with-classpath-exception | `c034eb1afb158987dbb53a5fea0cadf611c8dae8daadd59c44d9d5ab70129cef` |
| common | jakarta.servlet.jsp:jakarta.servlet.jsp-api:3.1.1 | JSP API | EPL-2.0 OR GPL-2.0-with-classpath-exception | `429b24f0049baaad272f4e719fec564739ff33798741f4c94bcb3510944cc5e5` |
| common | jakarta.servlet.jsp.jstl:jakarta.servlet.jsp.jstl-api:3.0.2 | JSTL API | EPL-2.0 OR GPL-2.0-with-classpath-exception | `d55951aefedb543cb16193a873b92d22c40c3b8ba26cfa7ed9229eb118bb9c9b` |
| common | org.glassfish.web:jakarta.servlet.jsp.jstl:3.0.1 | JSTL 実装と TLD（製品は 3.0.2.redhat。TLD は全ファイル一致） | EPL-2.0 OR GPL-2.0-with-classpath-exception | `5cc6e60b9e74d38c25fe4f2d22dfd40577f5b8396bc885f7061cd2c525a43b86` |
| common | org.glassfish.expressly:expressly:5.0.0 | EL 実装（翻訳時の EL 検証） | EPL-2.0 OR GPL-2.0-with-classpath-exception | `b0c872737bb8381921b304d0952854666d1ba320b9b3c5bf4d70a09a86b61524` |
| common | jakarta.annotation:jakarta.annotation-api:2.1.1 | Annotation API | EPL-2.0 OR GPL-2.0-with-classpath-exception | `5f65fdaf424eee2b55e1d882ba9bb376be93fb09b37b808be6e22e8851c909fe` |
| common | jakarta.platform:jakarta.jakartaee-api:10.0.0 | その他の Jakarta EE 10 API（EAP が実行時に提供する型の解決用） | EPL-2.0 OR GPL-2.0-with-classpath-exception | `05e16b3fd69bdc0baf64e6dc4256f49a285fd663c88f918e07850bc8a388d610` |
| common | org.jboss.xnio:xnio-api:3.8.16.Final | Undertow の依存 | Apache-2.0 | `3572098fe1687dabd90f0222080fb158f63ca771c42ef1d39974434849f78bc4` |
| common | org.jboss.threads:jboss-threads:2.4.0.Final | Undertow の依存 | Apache-2.0 | `7e59aa84a7dbd9b607c5bc993b56595fd0081c0d8993cc32fe3b632be5a47418` |
| common | org.wildfly.common:wildfly-common:1.7.0.Final | Undertow の依存 | Apache-2.0 | `02baad428c4a0fc2f503795d08644752a15731fb51c3da1add108d5e6ac5d283` |
| common | org.wildfly.client:wildfly-client-config:1.0.1.Final | Undertow の依存 | Apache-2.0 | `80a4e963ce94ebb043ecb0f2c0e77d327f23dc87d81350b863752eedfa2c3bb3` |
| common | org.jboss.modules:jboss-modules:2.1.6.Final | モジュール式クラスローダー（製品と同じ版） | Apache-2.0 AND Indiana University Extreme! Lab Software License 1.1.1 | `ea09e6c8410d57a5d3ae641241be6848bd4ab2e4363e0992a6e2b349229888c3` |

`EPL-2.0 OR GPL-2.0-with-classpath-exception` のものは、EPL-2.0 を選んで再配布しています。ソースコードは各座標の `-sources.jar`（Maven Central）で入手できます。
ライセンス本文と告知は、このフォルダーの各ファイルを参照してください。
