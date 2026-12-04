@echo off
SETLOCAL

IF DEFINED VSINSTALLDIR GOTO DISPATCH
FOR /F "tokens=1 delims=" %%F IN ('.\build-tools\scripts\vswhere.cmd') DO SET result=%%F
2>NUL CALL "%result%\Common7\Tools\VsDevCmd.bat"
IF ERRORLEVEL 1 echo "Failed to find an instance of Visual Studio. Please check it is correctly installed."

:DISPATCH
IF /I "%~1"=="Prepare" GOTO Prepare_CASE
IF /I "%~1"=="Build" GOTO Build_CASE
IF /I "%~1"=="Pack" GOTO Pack_CASE
GOTO DEFAULT_CASE

:Prepare_CASE
    dotnet msbuild Microsoft.Android.slnx -t:Prepare -nodeReuse:false || EXIT /B 1
    EXIT /B 0
:Build_CASE
    CALL dotnet-local.cmd build Microsoft.Android.slnx -nodeReuse:false || EXIT /B 1
    EXIT /B 0
:Pack_CASE
    CALL dotnet-local.cmd build Microsoft.Android.slnx -t:PackDotNet -nodeReuse:false || EXIT /B 1
    EXIT /B 0
:DEFAULT_CASE
    dotnet msbuild Microsoft.Android.slnx -t:Prepare -nodeReuse:false || EXIT /B 1
    CALL dotnet-local.cmd build Microsoft.Android.slnx -nodeReuse:false || EXIT /B 1
    CALL dotnet-local.cmd build Microsoft.Android.slnx -t:BuildExtraApiLevels -nodeReuse:false || EXIT /B 1
    CALL dotnet-local.cmd build build-tools\create-packs\Microsoft.Android.Sdk.proj -t:ConfigureLocalWorkload -nodeReuse:false || EXIT /B 1
    EXIT /B 0
