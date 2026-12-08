@echo off
SETLOCAL

SET ROOT=%~dp0

IF EXIST "%ROOT%\bin\Release\dotnet\dotnet.exe" (
    SET XA_CONFIG=Release
) ELSE IF EXIST "%ROOT%\bin\Debug\dotnet\dotnet.exe" (
    SET XA_CONFIG=Debug
) ELSE (
    echo "You need to run 'msbuild Microsoft.Android.slnx /t:Prepare' first."
    goto :exit
)

SET XA_DOTNET_ROOT=%ROOT%\bin\%XA_CONFIG%\dotnet
SET PATH=%XA_DOTNET_ROOT%;%PATH%
SET DOTNET_CLI_HOME=%XA_DOTNET_ROOT%\cli-home

call "%XA_DOTNET_ROOT%\dotnet.exe" %*

:exit
