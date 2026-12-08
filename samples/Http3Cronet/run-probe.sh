#!/usr/bin/env bash
# Usage: run-probe.sh <serial> [am start extras...]
set -euo pipefail
serial="$1"; shift
pkg=net.dot.android.http3cronet
adb -s "$serial" reverse tcp:8443 tcp:8443 >/dev/null
adb -s "$serial" logcat -c
adb -s "$serial" shell am force-stop "$pkg"
adb -s "$serial" shell am start -W -n "$pkg/.MainActivity" "$@" >/dev/null
for _ in $(seq 1 100); do
	sleep 3
	adb -s "$serial" logcat -d -s Http3Probe:I | grep -q "DONE failures" && break
done
adb -s "$serial" logcat -d -s Http3Probe:I | sed -E 's/^.*Http3Probe: //'
adb -s "$serial" logcat -d | grep -E "FATAL|tombstone" || true
