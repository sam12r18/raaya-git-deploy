"""Regression: real FluentFTP over explicit TLS; advertised MLST/MLSD are rejected, LIST works.
Run with .NET 10, Python and OpenSSL. Loopback only; certificate generated and pinned for the test.
"""
import argparse
from pathlib import Path
import subprocess
import sys
import tempfile

root=Path(__file__).resolve().parent
parser=argparse.ArgumentParser(description=__doc__)
parser.add_argument("--dotnet",default="dotnet")
parser.add_argument("--no-restore",action="store_true")
args=parser.parse_args()
build=[args.dotnet,"build",str(root/"Probe.csproj"),"-m:1","-nr:false","-p:UseSharedCompilation=false"]
if args.no_restore: build.append("--no-restore")
subprocess.run(build,check=True)
with tempfile.TemporaryDirectory() as work:
    cert=str(Path(work)/"fixture.crt")
    key=str(Path(work)/"fixture.key")
    subprocess.run(["openssl","req","-x509","-newkey","rsa:2048","-nodes","-days","1","-keyout",key,"-out",cert,"-subj","/CN=127.0.0.1","-addext","subjectAltName=IP:127.0.0.1"],check=True,stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL)
    fingerprint=subprocess.check_output(["openssl","x509","-in",cert,"-noout","-fingerprint","-sha256"],text=True).split("=")[1].strip().replace(":","")
    server=subprocess.Popen([sys.executable,str(root/"server.py"),cert,key],stdout=subprocess.PIPE,stderr=subprocess.STDOUT,text=True)
    try:
        port_line=server.stdout.readline().strip()
        assert port_line.startswith("PORT "), port_line
        subprocess.run([args.dotnet,str(root/"bin/Debug/net10.0/Probe.dll"),port_line.split()[1],fingerprint],check=True,timeout=60)
    finally:
        server.terminate()
        server.wait(timeout=5)
