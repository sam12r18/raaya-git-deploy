# Local synthetic FTP service with deterministic files. No credentials or host data.
import socketserver, socket, sys, ssl
CTX=ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
CTX.load_cert_chain(sys.argv[1],sys.argv[2])
FILES={'/public_html/index.php':b'data','/public_html/second.php':b'evil','/public_html/.env':b'PASSWORD=fixture-long'}
WRITES=0
class Handler(socketserver.StreamRequestHandler):
    def handle(self):
        global WRITES
        ds=None
        def rep(line): self.wfile.write((line+'\r\n').encode()); self.wfile.flush()
        rep('220 Synthetic FTP ready')
        try:
            while line:=self.rfile.readline():
                command,_,arg=line.decode().strip().partition(' ')
                if command not in ('PASS','USER'): print(command,arg,flush=True)
                if command=='AUTH':
                    rep('234 AUTH TLS OK')
                    self.rfile.close();self.wfile.close()
                    self.connection=CTX.wrap_socket(self.connection,server_side=True)
                    self.rfile=self.connection.makefile('rb')
                    self.wfile=self.connection.makefile('wb')
                elif command in ('PBSZ','PROT'): rep('200 OK')
                elif command=='USER': rep('331 Username okay')
                elif command=='PASS': rep('230 Login okay')
                elif command=='SYST': rep('215 UNIX Type: L8')
                elif command=='FEAT': rep('211-Features\r\n MLST type*;size*;modify*;\r\n SIZE\r\n UTF8\r\n EPSV\r\n211 End')
                elif command in ('TYPE','OPTS','NOOP','CLNT'): rep('200 OK')
                elif command=='PWD': rep('257 "/"')
                elif command=='CWD': rep('250 Directory changed')
                elif command=='MLST':
                    rep('550 MLST disabled for this account')
                elif command=='SIZE': rep('213 '+str(len(FILES[arg])) if arg in FILES else '550 Not found')
                elif command in ('EPSV','PASV'):
                    ds=socket.socket();ds.bind(('127.0.0.1',0));ds.listen(1);port=ds.getsockname()[1]
                    rep('229 Entering Extended Passive Mode (|||'+str(port)+'|)' if command=='EPSV' else '227 Entering Passive Mode (127,0,0,1,'+str(port//256)+','+str(port%256)+')')
                elif command=='MLSD': rep('502 MLSD unsupported')
                elif command in ('LIST','RETR','STOR'):
                    if command in ('RETR','STOR') and arg not in FILES: rep('550 Not found');continue
                    rep('150 Opening data connection')
                    sock,_=ds.accept();sock=CTX.wrap_socket(sock,server_side=True)
                    with sock:
                        if command=='RETR': sock.sendall(FILES[arg])
                        elif command=='STOR':
                            assert arg=='/public_html/.env', arg
                            WRITES+=1
                            assert WRITES<=2, 'unexpected retry'
                            chunks=[]
                            while chunk:=sock.recv(32768): chunks.append(chunk)
                            FILES[arg]=b''.join(chunks)
                        elif command=='MLSD': sock.sendall(b'type=file;size=4;modify=20261224120000; index.php\r\ntype=file;size=4;modify=20261224120000; second.php\r\n')
                        elif arg.split()[-1:] == ['/']:
                            sock.sendall(b'drwxr-xr-x 1 owner group 0 Dec 24 12:00 public_html\r\n')
                        else:
                            for file,content in FILES.items():
                                sock.sendall(f'-rw------- 1 owner group {len(content)} Dec 24 12:00 {file.rsplit("/",1)[1]}\r\n'.encode())
                    ds.close();ds=None
                    rep('226 Transfer complete')
                elif command in ('DELE','MKD','RNFR','RNTO','APPE'): raise AssertionError('unexpected mutation '+command)
                elif command=='QUIT': rep('221 Bye');break
                else: rep('502 Unsupported')
        finally:
            if ds: ds.close()
class Server(socketserver.ThreadingTCPServer): allow_reuse_address=True
with Server(('127.0.0.1',0),Handler) as server:
    print('PORT',server.server_address[1],flush=True);server.serve_forever()
