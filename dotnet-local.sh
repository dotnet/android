#!/bin/bash
ROOT="$(dirname "${BASH_SOURCE}")"
FULLROOT="$(cd "${ROOT}"; pwd)"
for config in Release Debug ; do
    if [[ ! -x "${ROOT}/bin/${config}/dotnet/dotnet" ]] ; then
        continue
    fi
    XA_DOTNET_ROOT="${FULLROOT}/bin/${config}/dotnet"
    export PATH="${XA_DOTNET_ROOT}:${PATH}"
    exec "${ROOT}/bin/${config}/dotnet/dotnet" "$@"
done

echo "Run 'bash eng/install-dotnet.sh', add bin/Debug/dotnet to PATH, then build Microsoft.Android.slnx." >&2
exit 1
