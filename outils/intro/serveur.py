# Reçoit les images dessinées par intro.html : vers des fichiers .rgba (essai) ou vers l'encodeur (Rendu.exe flux ...).
import sys,http.server,subprocess,os,threading,time
port,dossier,sortie=int(sys.argv[1]),os.path.dirname(os.path.abspath(__file__)),sys.argv[2]
enc=subprocess.Popen(sys.argv[3:],stdin=subprocess.PIPE) if len(sys.argv)>3 else None
n=0;t0=time.time()
class H(http.server.BaseHTTPRequestHandler):
    def log_message(s,*a):pass
    def do_GET(s):
        ok=s.path.split('?')[0]=='/intro.html';s.send_response(200 if ok else 404);s.send_header('Content-Type','text/html; charset=utf-8');s.end_headers()
        if ok:s.wfile.write(open(dossier+'/intro.html','rb').read())
    def do_POST(s):
        global n
        d=s.rfile.read(int(s.headers['Content-Length']));fin=False
        if s.path=='/log':
            m=d.decode();print(m.encode('ascii','replace').decode(),round(time.time()-t0),'s',flush=True);fin=m=='fini' or m.startswith('ERREUR')
        elif enc:
            enc.stdin.write(d);n+=1
            if n%30==0:print(n,round(time.time()-t0),'s',flush=True)
        else:open(sortie+'/%s.rgba'%s.path.split('=')[1],'wb').write(d)
        s.send_response(200);s.end_headers()
        if fin:threading.Thread(target=srv.shutdown).start()
srv=http.server.HTTPServer(('127.0.0.1',port),H);srv.serve_forever()
if enc:enc.stdin.close();enc.wait()
