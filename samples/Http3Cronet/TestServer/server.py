#!/usr/bin/env python3
"""HTTPS (HTTP/1.1) test server for the Http3Probe local capability probes.

Usage: python3 server.py <certificate-directory> [port]
The certificate directory is created by the probe build (obj/<Provider>/test-certificates).
Expose it to a device with `adb reverse tcp:8443 tcp:8443`.
"""
import gzip
import hashlib
import ssl
import sys
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import parse_qs, urlparse


class Handler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"

    def log_message(self, fmt, *args):
        sys.stderr.write("%s %s\n" % (self.address_string(), fmt % args))

    def send_body(self, body, status=200, content_type="text/plain", headers=None):
        if isinstance(body, str):
            body = body.encode()
        self.send_response(status)
        self.send_header("Content-Type", content_type)
        self.send_header("Content-Length", str(len(body)))
        for name, value in (headers or {}).items():
            self.send_header(name, value)
        self.end_headers()
        self.wfile.write(body)

    def read_body(self):
        if self.headers.get("Transfer-Encoding", "").lower() == "chunked":
            data = bytearray()
            while True:
                size = int(self.rfile.readline().split(b";")[0].strip(), 16)
                if size == 0:
                    self.rfile.readline()
                    return bytes(data)
                data += self.rfile.read(size)
                self.rfile.readline()
        return self.rfile.read(int(self.headers.get("Content-Length", "0")))

    def do_GET(self):
        url = urlparse(self.path)
        query = parse_qs(url.query)
        if url.path == "/hello":
            self.send_body("hello")
        elif url.path == "/headers":
            body = "".join(f"{k.lower()}: {v}\n" for k, v in self.headers.items()).encode()
            if "gzip" in self.headers.get("Accept-Encoding", ""):
                self.send_body(gzip.compress(body), headers={"Content-Encoding": "gzip"})
            else:
                self.send_body(body)
        elif url.path == "/stream":
            size = int(query.get("size", ["1000000"])[0])
            self.send_response(200)
            self.send_header("Content-Type", "application/octet-stream")
            self.send_header("Content-Length", str(size))
            self.end_headers()
            chunk = b"x" * 65536
            while size > 0:
                n = min(size, len(chunk))
                self.wfile.write(chunk[:n])
                size -= n
        elif url.path == "/redirect":
            self.redirect(query)
        elif url.path == "/cookies":
            self.send_body(self.headers.get("Cookie", ""))
        elif url.path == "/slow":
            self.send_response(200)
            self.send_header("Content-Type", "text/plain")
            self.send_header("Content-Length", "100")
            self.end_headers()
            try:
                for _ in range(100):
                    self.wfile.write(b".")
                    self.wfile.flush()
                    time.sleep(0.1)
            except (BrokenPipeError, ConnectionResetError, ssl.SSLError):
                pass
        else:
            self.send_body("not found", 404)

    def do_POST(self):
        url = urlparse(self.path)
        body = self.read_body()
        if url.path == "/sha256":
            self.send_body(hashlib.sha256(body).hexdigest())
        elif url.path == "/redirect":
            self.redirect(parse_qs(url.query))
        else:
            self.send_body("not found", 404)

    def redirect(self, query):
        self.send_body("", int(query.get("code", ["302"])[0]), headers={
            "Location": query.get("to", ["/hello"])[0],
            "Set-Cookie": "probe=redirect; Path=/; Secure",
        })


def main():
    cert_dir = sys.argv[1]
    port = int(sys.argv[2]) if len(sys.argv) > 2 else 8443
    context = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
    context.load_cert_chain(f"{cert_dir}/server-chain.pem", f"{cert_dir}/server.key")
    server = ThreadingHTTPServer(("127.0.0.1", port), Handler)
    server.socket = context.wrap_socket(server.socket, server_side=True)
    print(f"listening on https://127.0.0.1:{port}", flush=True)
    server.serve_forever()


if __name__ == "__main__":
    main()
