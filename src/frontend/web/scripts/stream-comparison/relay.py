"""Disposable Gateway fixture only. Stream a fixed Narad subscription to stdout."""
import base64
import http.client
import json
import pathlib
import socket
import ssl
import sys

root = pathlib.Path(sys.argv[1])
if root.parent != pathlib.Path('/tmp') or not root.name.startswith('kautuka-emulator.') or root.is_symlink() or root.stat().st_mode & 0o777 != 0o700:
    raise ValueError("Private fixture directory required")
invitation = (root / 'invitation').read_text().split('#')[1]
encoded = json.loads(base64.urlsafe_b64decode(invitation + '==='))['certificate']
context = ssl.create_default_context(cadata=ssl.DER_cert_to_PEM_cert(base64.b64decode(encoded)))
context.minimum_version = ssl.TLSVersion.TLSv1_3
context.load_cert_chain(root / 'browser.pem')
with socket.socket(socket.AF_UNIX) as sock:
    sock.settimeout(60)
    sock.connect(str(root / 'g.sock'))
    with context.wrap_socket(sock, server_hostname='kautuka.internal') as conn:
        conn.sendall(b'GET /api/narad/v1/sessions/session-1/stream?afterSessionSequence=0&agentId=agent-1&hydrate=true&includeWatch=true HTTP/1.1\r\nHost: kautuka.internal\r\nAccept: text/event-stream\r\nConnection: close\r\n\r\n')
        response = http.client.HTTPResponse(conn)
        response.begin()
        if response.status != 200:
            raise ValueError("Fixture stream unavailable")
        while block := response.read1(32768):
            sys.stdout.buffer.write(block)
            sys.stdout.buffer.flush()
