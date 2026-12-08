#!/usr/bin/env bash
# Creates a disposable local CA plus a localhost server certificate for the probe.
# The output lives under obj/ and is never committed.
set -euo pipefail
umask 077

out="$1"
mkdir -p "$out"

openssl req -x509 -newkey rsa:2048 -nodes -days 7 -sha256 \
	-subj "/CN=Http3Cronet disposable test CA" \
	-addext "basicConstraints=critical,CA:TRUE" \
	-addext "keyUsage=critical,keyCertSign,cRLSign" \
	-keyout "$out/test_ca.key" -out "$out/test_ca.pem" 2>/dev/null

openssl req -newkey rsa:2048 -nodes -sha256 \
	-subj "/CN=localhost" \
	-keyout "$out/server.key" -out "$out/server.csr" 2>/dev/null

cat > "$out/server.ext" <<'EXT'
basicConstraints=CA:FALSE
keyUsage=critical,digitalSignature,keyEncipherment
extendedKeyUsage=serverAuth
subjectAltName=DNS:localhost,IP:127.0.0.1,IP:10.0.2.2
EXT

openssl x509 -req -days 7 -sha256 -in "$out/server.csr" \
	-CA "$out/test_ca.pem" -CAkey "$out/test_ca.key" -CAcreateserial \
	-extfile "$out/server.ext" -out "$out/server.pem" 2>/dev/null

cat "$out/server.pem" "$out/test_ca.pem" > "$out/server-chain.pem"
chmod 644 "$out/test_ca.pem"
