#!/usr/bin/env python3
"""Two versions of Xray-core against each other on loopback, before a new version is frozen.

Every kind of connection the app writes (VLESS, VMess, Trojan over raw, WS, gRPC, HTTPUpgrade, XHTTP in its modes, mKCP; TLS, REALITY, Vision,
mux) runs as new client -> old server (what people have on the day of the update), new -> new and old -> old (the control: a BAD there is a fault
of this rig or of the network, not of the new version). Each pair moves 20 MB down and 5 MB up inside HTTPS, 8 downloads at once, and 5 UDP packets.
The servers of a subscription cover only the transports it has: this covers the rest. REALITY needs the network (www.microsoft.com is the cover site).

Usage: tools/xray_matrix.py OLD_XRAY NEW_XRAY WORK_DIR      (Linux binaries: `go build ./main` of both versions; about 6 minutes)
"""
import json,subprocess,os,time,socket,threading,ssl,http.server,uuid,struct,sys,concurrent.futures as cf
if len(sys.argv)!=4: sys.exit(__doc__)
D=os.path.abspath(sys.argv[3]); os.makedirs(D,exist_ok=True); os.chmod(D,0o700)
XR={'old':os.path.abspath(sys.argv[1]),'new':os.path.abspath(sys.argv[2])}
def sh(*a): return subprocess.run(a,capture_output=True,text=True).stdout
if not os.path.exists(D+'/c.crt'):
    sh('openssl','req','-x509','-newkey','ec','-pkeyopt','ec_paramgen_curve:P-256','-nodes','-days','30','-subj','/CN=t.example','-addext','subjectAltName=DNS:t.example','-keyout',D+'/c.pem','-out',D+'/c.crt')
def free():
    s=socket.socket(); s.bind(('127.0.0.1',0)); p=s.getsockname()[1]; s.close(); return p
BIG=os.urandom(1<<20)
class H(http.server.BaseHTTPRequestHandler):
    protocol_version='HTTP/1.1'
    def log_message(self,*a): pass
    def do_GET(self):
        self.send_response(200); self.send_header('Content-Length',str(20<<20)); self.end_headers()
        for _ in range(20): self.wfile.write(BIG)
    def do_POST(self):
        n=int(self.headers['Content-Length']); left=n
        while left:
            b=self.rfile.read(min(left,1<<16))
            if not b: break
            left-=len(b)
        r=str(n-left).encode(); self.send_response(200); self.send_header('Content-Length',str(len(r))); self.end_headers(); self.wfile.write(r)
web=http.server.ThreadingHTTPServer(('127.0.0.1',0),H); c=ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER); c.load_cert_chain(D+'/c.crt',D+'/c.pem'); web.socket=c.wrap_socket(web.socket,server_side=True); WP=web.server_address[1]
threading.Thread(target=web.serve_forever,daemon=True).start()
u=socket.socket(socket.AF_INET,socket.SOCK_DGRAM); u.bind(('127.0.0.1',0)); UP=u.getsockname()[1]
def echo():
    while True:
        d,a=u.recvfrom(4096); u.sendto(b'E'+d,a)
threading.Thread(target=echo,daemon=True).start()
open(D+'/up','wb').write(os.urandom(5<<20))
k=sh(XR['old'],'x25519').split('\n'); PRIV=k[0].split(':')[1].strip(); PUB=k[1].split(':')[1].strip()
ID=str(uuid.uuid4()); SNI='www.microsoft.com'
def tls(alpn=None): return ('tls',{'serverName':'t.example','fingerprint':'chrome','certificates':[{'usage':'verify','certificateFile':D+'/c.crt'}],**({'alpn':alpn} if alpn else {})},{'certificates':[{'certificateFile':D+'/c.crt','keyFile':D+'/c.pem'}],**({'alpn':alpn} if alpn else {})})
real=('reality',{'serverName':SNI,'fingerprint':'chrome','publicKey':PUB,'shortId':'ab12'},{'dest':SNI+':443','serverNames':[SNI],'privateKey':PRIV,'shortIds':['ab12']})
none=('none',None,None)
x=lambda mode,**e:('xhttp',{'path':'/x','mode':mode,**({'extra':e} if e else {})})
V='xtls-rprx-vision'
CASES=[('vless',('tcp',None),real,V,0),('vless',('tcp',None),tls(),V,0),('vless',('tcp',None),real,'',0),('vless',('tcp',None),real,'',8),('vless',('tcp',None),tls(),'',8),
 ('vless',x('auto'),real,'',0),('vless',x('packet-up'),real,'',0),('vless',x('stream-up'),real,'',0),('vless',x('stream-one'),real,'',0),('vless',x('packet-up',xPaddingBytes='100-1000',xmux={'maxConcurrency':'8-16'}),tls(['h2']),'',0),('vless',x('auto'),tls(['h2']),'',0),
 ('vless',('grpc',{'serviceName':'g'}),real,'',0),('vless',('httpupgrade',{'path':'/h'}),tls(),'',0),('vless',('ws',{'path':'/w?ed=2048'}),tls(),'',8),('vless',('kcp',{}),none,'',0),
 ('vmess',('tcp',None),none,'',0),('vmess',('tcp',None),tls(),'',8),('vmess',('ws',{'path':'/w'}),tls(),'',0),('vmess',('grpc',{'serviceName':'g'}),tls(['h2']),'',0),('vmess',x('packet-up'),tls(['h2']),'',0),('vmess',('kcp',{}),none,'',0),
 ('trojan',('tcp',None),tls(),'',0),('trojan',('tcp',None),real,'',0),('trojan',('ws',{'path':'/w'}),tls(),'',0),('trojan',('grpc',{'serviceName':'g'}),tls(['h2']),'',0),('trojan',x('auto'),tls(['h2']),'',0),('trojan',('httpupgrade',{'path':'/h'}),tls(),'',0)]
KEY={'xhttp':'xhttpSettings','grpc':'grpcSettings','ws':'wsSettings','httpupgrade':'httpupgradeSettings','kcp':'kcpSettings'}
def ss(t,s,i):
    r={'network':t[0],'security':s[0]}
    if t[1] is not None: r[KEY[t[0]]]=t[1]
    if s[i]: r[s[0]+'Settings']=s[i]
    return r
def udp(port):
    t=socket.create_connection(('127.0.0.1',port),5); t.settimeout(8); t.sendall(b'\5\1\0'); t.recv(2); t.sendall(b'\5\3\0\1\0\0\0\0\0\0'); r=t.recv(10); rp=struct.unpack('>H',r[8:10])[0]
    s=socket.socket(socket.AF_INET,socket.SOCK_DGRAM); s.settimeout(3); ok=0
    for i in range(5):
        m=b'm%d'%i; s.sendto(b'\0\0\0\1'+socket.inet_aton('127.0.0.1')+struct.pack('>H',UP)+m,('127.0.0.1',rp))
        try:
            d,_=s.recvfrom(4096); ok+=d.endswith(b'E'+m)
        except OSError: pass
    return ok
def one(case,cv,sv,n):
    p,t,s,flow,mux=case; sp,cp=free(),free()
    srv={'vless':{'clients':[{'id':ID,'flow':flow}],'decryption':'none'},'vmess':{'clients':[{'id':ID}]},'trojan':{'clients':[{'password':'pw-'+ID}]}}[p]
    cs={'address':'127.0.0.1','port':sp}
    if p=='vless': cs.update(id=ID,encryption='none',**({'flow':flow} if flow else {}))
    elif p=='vmess': cs.update(id=ID,security='auto')
    else: cs.update(password='pw-'+ID)
    ob={'protocol':p,'tag':'o','settings':cs,'streamSettings':ss(t,s,1)}
    if mux:
        if cv=='new': cs['multiplex']={'maxInnerConns':128,'xudpMaxInnerConns':16,'xudpProxyUDP443':'reject'}
        else: ob['mux']={'enabled':True,'concurrency':mux,'xudpConcurrency':16,'xudpProxyUDP443':'reject'}
    fs={'log':{'loglevel':'warning'},'inbounds':[{'listen':'127.0.0.1','port':sp,'protocol':p,'settings':srv,'streamSettings':ss(t,s,2)}],'outbounds':[{'protocol':'freedom','settings':{'finalRules':[{'action':'allow'}]}}]}
    fc={'log':{'loglevel':'warning'},'inbounds':[{'listen':'127.0.0.1','port':cp,'protocol':'socks','settings':{'udp':True,'ip':'127.0.0.1'}}],'outbounds':[ob]}
    ps=[]; r={}
    env={**os.environ,'SSL_CERT_FILE':D+'/c.crt'}
    for nm,v,f in (('s',sv,fs),('c',cv,fc)):
        fn=f'{D}/{n}-{nm}.json'; json.dump(f,open(fn,'w')); ps.append(subprocess.Popen([XR[v],'run','-c',fn],stdout=open(f'{D}/{n}-{nm}.log','w'),stderr=subprocess.STDOUT,env=env))
    try:
        for _ in range(60):
            try: socket.create_connection(('127.0.0.1',cp),.2).close(); break
            except OSError: time.sleep(.1)
        def curl(*a):
            q=subprocess.run(['curl','-sk','-m','30','-x',f'socks5h://127.0.0.1:{cp}','-w','%{size_download} %{time_total}',*a,f'https://127.0.0.1:{WP}/'],capture_output=True,text=True); return q.stdout.split()
        a=curl('-o','/dev/null'); r['down']=len(a)==2 and int(a[0])==20<<20
        b=subprocess.run(['curl','-sk','-m','30','-x',f'socks5h://127.0.0.1:{cp}','--data-binary','@'+D+'/up',f'https://127.0.0.1:{WP}/'],capture_output=True,text=True).stdout; r['up']=b==str(5<<20)
        with cf.ThreadPoolExecutor(8) as ex: r['par']=sum(len(q)==2 and int(q[0])==20<<20 for q in ex.map(lambda _:curl('-o','/dev/null'),range(8)))
        try: r['udp']=udp(cp)
        except Exception as e: r['udp']=type(e).__name__
    finally:
        for q in ps: q.kill(); q.wait()
    return r
bad=0
for i,case in enumerate(CASES):
    nm=f"{case[0]}/{case[1][0]}{'/'+case[1][1]['mode'] if case[1][0]=='xhttp' else ''}/{case[2][0]}{'/vision' if case[3] else ''}{'/mux' if case[4] else ''}"
    for cv,sv in (('new','old'),('new','new'),('old','old')):
        r=one(case,cv,sv,f'{i}-{cv}-{sv}'); good=r.get('down') and r.get('up') and r.get('par')==8 and r.get('udp')==5; bad+=not good
        print('ok  ' if good else 'BAD ',nm,cv,'->',sv,'' if good else r,flush=True)
print('MATRIX DONE bad',bad); sys.exit(1 if bad else 0)
