#!/usr/bin/env bash
#
# Provisions the .NET SDK into bin/$Configuration/dotnet/.
#
# The SDK version is read from eng/Versions.props (single source of truth
# kept up to date by darc when Microsoft.NET.Sdk flows from dotnet/dotnet),
# so global.json does not need a 'tools.dotnet' pin.
#
# Inputs (env vars):
#   CONFIGURATION   - Debug (default) or Release; controls install path.
#

set -euo pipefail

scriptroot="$( cd -P "$( dirname "${BASH_SOURCE[0]}" )" && pwd )"
repo_root="$( cd -P "$scriptroot/.." && pwd )"

configuration="${CONFIGURATION:-Debug}"

versions_props="$repo_root/eng/Versions.props"
sdk_version="$(sed -n 's|.*<MicrosoftNETSdkPackageVersion>\([^<]*\)</MicrosoftNETSdkPackageVersion>.*|\1|p' "$versions_props" | head -n 1)"
if [[ -z "$sdk_version" ]]; then
  echo "error: could not read <MicrosoftNETSdkPackageVersion> from $versions_props" >&2
  exit 1
fi

install_dir="$repo_root/bin/$configuration/dotnet"
mkdir -p "$install_dir"

# Download Microsoft's official dotnet-install.sh (cached under
# $install_dir to avoid hitting the CDN on idempotent re-runs). Download
# to a temp file and atomically `mv` into place so a failed/interrupted
# download cannot poison the cache. Invoke via `bash` so the executable
# bit isn't needed (Windows clones often strip it).
install_script="$install_dir/dotnet-install.sh"
if [[ ! -f "$install_script" ]]; then
  install_script_tmp="$install_script.tmp.$$"
  trap 'rm -f "$install_script_tmp"' EXIT
  # Retry all curl failures without requiring newer --retry-all-errors support.
  delay=2
  for attempt in 1 2 3 4 5; do
    if curl -fsSL "https://builds.dotnet.microsoft.com/dotnet/scripts/v1/dotnet-install.sh" -o "$install_script_tmp"; then
      break
    else
      download_exit_code=$?
    fi
    if [[ $attempt -eq 5 ]]; then
      echo "error: dotnet-install.sh download failed after $attempt attempts (curl exit $download_exit_code)" >&2
      exit "$download_exit_code"
    fi
    echo "warning: dotnet-install.sh download failed (curl exit $download_exit_code, attempt $attempt/5), retrying in ${delay}s" >&2
    sleep "$delay"
    delay=$((delay * 2))
  done
  mv "$install_script_tmp" "$install_script"
  trap - EXIT
fi

echo "Installing .NET SDK $sdk_version into $install_dir"
bash "$install_script" --version "$sdk_version" --install-dir "$install_dir" --no-path

# Patch the private .NET SDK before any MSBuild server/worker node caches the unpatched targets.
sdk_targets_dir="$install_dir/sdk/$sdk_version/Sdks/Microsoft.NET.Sdk/targets"
platform_targets_src="$repo_root/eng/dotnet-sdk/Microsoft.NET.Sdk.PlatformPackages.targets"
platform_patch="$repo_root/eng/dotnet-sdk/Microsoft.NET.Sdk.PlatformPackages.patch"
tfi_path="$sdk_targets_dir/Microsoft.NET.TargetFrameworkInference.targets"
if [[ ! -f "$tfi_path" ]]; then
  echo "error: could not locate Microsoft.NET.Sdk targets in '$sdk_targets_dir'" >&2
  exit 1
fi
cp "$platform_targets_src" "$sdk_targets_dir/Microsoft.NET.Sdk.PlatformPackages.targets"
if ! (cd "$sdk_targets_dir" && GIT_CEILING_DIRECTORIES=":$install_dir" git apply --ignore-whitespace --reverse --check "$platform_patch" 2>/dev/null); then
  (cd "$sdk_targets_dir" && GIT_CEILING_DIRECTORIES=":$install_dir" git apply --ignore-whitespace "$platform_patch")
fi
if ! grep -q "Microsoft.NET.Sdk.PlatformPackages.targets" "$tfi_path"; then
  echo "error: failed to patch '$tfi_path'" >&2
  exit 1
fi
