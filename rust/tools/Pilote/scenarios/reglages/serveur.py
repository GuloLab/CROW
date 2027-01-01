# Fausse page de GitHub, pour les essais de la mise à jour. Le mode est relu à chaque demande dans mode.txt.
import hashlib, json, time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
GOOD = bytes(range(256)) * 16384  # 4 Mo
class H(BaseHTTPRequestHandler):
    def log_message(self, *a): pass
    def do_GET(self):
        mode = open('mode.txt').read().strip()
        print(mode, self.path, dict(self.headers), flush=True)
        if mode == 'absent': self.send_error(404); return
        if '/repos/' in self.path:
            body = json.dumps({'tag_name': 'v9.9.9', 'draft': False, 'prerelease': False, 'assets': [{'name': 'CROW-9.9.9.exe', 'size': len(GOOD), 'digest': 'sha256:' + hashlib.sha256(GOOD).hexdigest()}]}).encode()
        elif self.path.startswith('/objet'): body = GOOD if mode != 'abime' else GOOD[:-1] + b'x'
        else: self.send_response(302); self.send_header('Location', f'http://127.0.0.1:{PORT}/objet'); self.end_headers(); return
        self.send_response(200); self.send_header('Content-Length', str(len(body))); self.end_headers()
        try:
            for i in range(0, len(body), 65536): self.wfile.write(body[i:i + 65536]); mode == 'lent' and time.sleep(.1)
        except OSError: print('coupé', flush=True)
s = ThreadingHTTPServer(('127.0.0.1', 0), H); PORT = s.server_port
open('serveur.txt', 'w').write(f'http://127.0.0.1:{PORT}')
s.serve_forever()
