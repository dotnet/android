#!/bin/bash
ROOT="$(dirname "${BASH_SOURCE}")"
FULLROOT="$(cd "${ROOT}"; pwd)"
for config in Release Debug ; do
    if [[ ! -x "${ROOT}/bin/${config}/dotnet/dotnet" ]] ; then
        continue
    fi
    XA_DOTNET_ROOT="${FULLROOT}/bin/${config}/dotnet"
    export PATH="${XA_DOTNET_ROOT}:${PATH}"
    export DOTNET_CLI_HOME="${XA_DOTNET_ROOT}/cli-home"
    exec "${ROOT}/bin/${config}/dotnet/dotnet" "$@"
done

echo "You need to run 'make prepare' first." >&2
exit 1
