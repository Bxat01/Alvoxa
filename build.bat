@echo off
setlocal
cd /d "%~dp0"

rem ---------------------------------------------------------------------
rem  Build the Alvoxa desktop app.
rem
rem  Build dependencies are downloaded from NuGet into LocalAppData, not
rem  stored in the source tree. The .NET Framework 4.8 runtime is part of
rem  supported versions of Windows.
rem
rem  Two ways in, tried in this order:
rem
rem   1. a real MSBuild - Visual Studio 2022 or Build Tools.   The normal
rem      case, and what most machines have.
rem   2. the .NET Framework MSBuild that ships with Windows, pointed at
rem      the Roslyn compiler restored into LocalAppData.
rem ---------------------------------------------------------------------

set "CSPROJ=%~dp0desktop\Alvoxa.Desktop.csproj"
set "BUILD_DEPENDENCIES=%LOCALAPPDATA%\Alvoxa\build-deps"
set "WEBVIEW_PACKAGE=%BUILD_DEPENDENCIES%\Microsoft.Web.WebView2.1.0.4258.31"
set "CSCTOOL=%BUILD_DEPENDENCIES%\Microsoft.Net.Compilers.Toolset.4.14.0\tasks\net472"
set "MSBUILD="

echo Restoring pinned build dependencies outside the source tree...
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0tools\restore-build-dependencies.ps1"
if errorlevel 1 exit /b 1

if exist "%ProgramFiles%\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe" set "MSBUILD=%ProgramFiles%\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe"
if "%MSBUILD%"=="" if exist "%ProgramFiles(x86)%\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe" set "MSBUILD=%ProgramFiles(x86)%\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe"
if "%MSBUILD%"=="" if exist "%ProgramFiles%\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\MSBuild.exe" set "MSBUILD=%ProgramFiles%\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\MSBuild.exe"
if "%MSBUILD%"=="" if exist "%ProgramFiles%\Microsoft Visual Studio\2022\Professional\MSBuild\Current\Bin\MSBuild.exe" set "MSBUILD=%ProgramFiles%\Microsoft Visual Studio\2022\Professional\MSBuild\Current\Bin\MSBuild.exe"
if "%MSBUILD%"=="" if exist "%ProgramFiles%\Microsoft Visual Studio\2022\Enterprise\MSBuild\Current\Bin\MSBuild.exe" set "MSBUILD=%ProgramFiles%\Microsoft Visual Studio\2022\Enterprise\MSBuild\Current\Bin\MSBuild.exe"

if "%MSBUILD%"=="" (
    where msbuild >nul 2>&1
    if not errorlevel 1 set "MSBUILD=msbuild"
)

rem --- the .NET Framework MSBuild fallback ------------------------------
if "%MSBUILD%"=="" (
    if exist "%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\MSBuild.exe" (
        set "MSBUILD=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\MSBuild.exe"
    )
)

if "%MSBUILD%"=="" (
    echo.
    echo   The .NET Framework MSBuild tools were not found.
    echo.
    echo   Install Visual Studio 2022 Build Tools with the ".NET desktop
    echo   build tools" workload, then run this again.
    echo.
    if not "%ALVOXA_QUIET%"=="1" pause
    exit /b 1
)

echo Building the Alvoxa desktop app...
set "OUTPUT_PATH=bin\Release"
if not "%ALVOXA_BUILD_OUTPUT%"=="" set "OUTPUT_PATH=%ALVOXA_BUILD_OUTPUT%"
"%MSBUILD%" "%CSPROJ%" /p:Configuration=Release /p:OutputPath="%OUTPUT_PATH%" /p:CscToolPath="%CSCTOOL%" /p:WebView2PackagePath="%WEBVIEW_PACKAGE%" /nologo /v:m

if errorlevel 1 (
    echo.
    echo   The build failed - the errors are right above.
    echo.
    if not "%ALVOXA_QUIET%"=="1" pause
    exit /b 1
)

echo.
echo   Done: %OUTPUT_PATH%\Alvoxa.exe
echo.
endlocal
