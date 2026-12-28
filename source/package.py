"""Package an already-built release. Keep the signing key outside the checkout."""
import base64
import hashlib
from pathlib import Path
import re
import subprocess
import sys
import zipfile

root = Path(__file__).resolve().parents[1]
dist = root / 'dist'
exe = Path(sys.argv[1]).read_bytes()
key = Path(sys.argv[2]).resolve()
if root in key.parents:
    raise ValueError('Store the signing key outside the checkout')
modulus = subprocess.check_output(['openssl', 'rsa', '-in', str(key), '-modulus', '-noout'])
public = base64.b64encode(bytes.fromhex(modulus.decode().split('=')[1])).decode()
if public not in (root / 'source/Update.cs').read_text(encoding='utf-8'):
    raise ValueError('Wrong signing key')
version = re.search(r'AssemblyVersion\("([\d.]+)"\)', (root / 'source/Main.cs').read_text(encoding='utf-8')).group(1)
message = (version+'\n'+hashlib.sha256(exe).hexdigest()+'\n').encode()
signature = subprocess.check_output(['openssl', 'dgst', '-sha256', '-sign', str(key)], input=message)
dist.mkdir(exist_ok=True)
(dist / 'SwitchLink.exe').write_bytes(exe)
(dist / 'update.txt').write_bytes(message+base64.b64encode(signature)+b'\n')
with zipfile.ZipFile(dist / 'SwitchLink-Windows.zip', 'w', compression=zipfile.ZIP_DEFLATED) as z:
    z.write(dist / 'SwitchLink.exe', 'SwitchLink.exe')
    z.write(root / 'README.txt', 'README.txt')
    z.write(root / 'NOTICE.txt', 'NOTICE.txt')
