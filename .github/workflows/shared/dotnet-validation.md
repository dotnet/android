---
description: Shared disposable .NET and Android validation directories

env:
  DOTNET_VALIDATION_ROOT: /tmp/gh-aw/agent/dotnet-validation
  DOTNET_VALIDATION_TMP: /tmp/gh-aw/agent/dotnet-validation/tmp
  CONFIGURATION: Debug
  DOTNET_CLI_HOME: /tmp/gh-aw/agent/dotnet-validation/dotnet-cli-home
  DOTNET_DOTNETUP_DATA_DIR: /tmp/gh-aw/agent/dotnet-validation/dotnetup
  NUGET_PACKAGES: /tmp/gh-aw/agent/dotnet-validation/nuget-packages
  NUGET_HTTP_CACHE_PATH: /tmp/gh-aw/agent/dotnet-validation/nuget-http-cache
  NUGET_PLUGINS_CACHE_PATH: /tmp/gh-aw/agent/dotnet-validation/nuget-plugins-cache
  NUGET_SCRATCH: /tmp/gh-aw/agent/dotnet-validation/nuget-scratch
  AndroidToolchainCacheDirectory: /tmp/gh-aw/agent/dotnet-validation/android-archives
  AndroidToolchainDirectory: /tmp/gh-aw/agent/dotnet-validation/android-toolchain
  AndroidSdkDirectory: /tmp/gh-aw/agent/dotnet-validation/android-toolchain/sdk
  AndroidNdkDirectory: /tmp/gh-aw/agent/dotnet-validation/android-toolchain/ndk

steps:
  - name: Prepare disposable .NET validation directories
    run: |
      mkdir -p /tmp/gh-aw/agent/dotnet-validation/{dotnet-cli-home,nuget-packages,nuget-http-cache,nuget-plugins-cache,nuget-scratch,tmp} \
        /tmp/gh-aw/agent/dotnet-validation/{android-archives,android-toolchain/{sdk,ndk}} \
        "$GITHUB_WORKSPACE"/bin/Debug "$GITHUB_WORKSPACE"/obj
---
