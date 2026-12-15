@echo off
setlocal
set "ROOT=%~dp0.."
set "BUILD=%~dp0build"
set "DIST=%~dp0dist"
set "PREREQUISITES=%~dp0build\prerequisites"
set "VENV=%~dp0.venv"
set "PY=%VENV%\Scripts\python.exe"
set "MSBUILD=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\MSBuild.exe"
set "BUILD_DEPENDENCIES=%LOCALAPPDATA%\Alvoxa\build-deps"
set "CSCTOOL=%BUILD_DEPENDENCIES%\Microsoft.Net.Compilers.Toolset.4.14.0\tasks\net472"
set "WEBVIEW_PACKAGE=%BUILD_DEPENDENCIES%\Microsoft.Web.WebView2.1.0.4258.31"
set "WEBVIEW_BOOTSTRAPPER=%PREREQUISITES%\MicrosoftEdgeWebview2Setup.exe"
set "ALVOXA_BUILD_OUTPUT=%BUILD%\desktop-build"
set "ALVOXA_DESKTOP_OUTPUT=%ALVOXA_BUILD_OUTPUT%"

cd /d "%ROOT%"

echo Building the Alvoxa desktop application...
call "%ROOT%\build.bat"
if errorlevel 1 exit /b 1

if not exist "%PY%" (
    echo Creating the isolated packaging environment...
    py -3.13 -m venv "%VENV%"
    if errorlevel 1 exit /b 1
)

echo Installing packaging and engine dependencies...
"%PY%" -m pip install --disable-pip-version-check -r "%~dp0requirements-build.txt" -r "%ROOT%\requirements.txt"
if errorlevel 1 exit /b 1
"%PY%" -m pip install --disable-pip-version-check --no-deps "discord-native-voice==0.1.1"
if errorlevel 1 exit /b 1

if not exist "%BUILD%" mkdir "%BUILD%"
if not exist "%BUILD%\engine" mkdir "%BUILD%\engine"
if not exist "%PREREQUISITES%" mkdir "%PREREQUISITES%"

if not exist "%WEBVIEW_BOOTSTRAPPER%" (
    echo Downloading the official WebView2 online bootstrapper...
    curl.exe -fL --retry 3 "https://go.microsoft.com/fwlink/p/?LinkId=2124703" -o "%WEBVIEW_BOOTSTRAPPER%"
    if errorlevel 1 exit /b 1
)

echo Bundling the Python engine...
"%PY%" -m PyInstaller --noconfirm --clean --onefile --console ^
    --name AlvoxaEngine ^
    --icon "%ROOT%\desktop\Assets\alvoxa.ico" ^
    --version-file "%~dp0version_info.txt" ^
    --distpath "%BUILD%\engine" ^
    --workpath "%BUILD%\pyinstaller-work" ^
    --specpath "%BUILD%\pyinstaller-spec" ^
    --paths "%ROOT%" ^
    --add-data "%ROOT%\engine;engine" ^
    --collect-all discord ^
    --collect-all discord.ext.native_voice ^
    --collect-all imageio_ffmpeg ^
    --collect-all davey ^
    --collect-all aiohttp ^
    --collect-all websockets ^
    --collect-submodules engine ^
    --hidden-import=engine ^
    --hidden-import=engine.__main__ ^
    --hidden-import=engine.server ^
    --hidden-import=engine.protocol ^
    --hidden-import=engine.controller ^
    --hidden-import=engine.loop ^
    "%~dp0engine_entry.py"
if errorlevel 1 exit /b 1

echo Creating the shared application payload...
"%PY%" "%~dp0build_payload.py"
if errorlevel 1 exit /b 1

echo Building the single-file portable launcher...
"%MSBUILD%" "%~dp0portable\Alvoxa.Portable.csproj" /p:Configuration=Release /p:CscToolPath="%CSCTOOL%" /p:WebView2PackagePath="%WEBVIEW_PACKAGE%" /nologo /v:m
if errorlevel 1 exit /b 1
copy /y "%BUILD%\portable-build\Alvoxa-Portable.exe" "%DIST%\Alvoxa-Portable-v0.0.5.exe" >nul
if errorlevel 1 exit /b 1

set "ISCC="
if exist "%LOCALAPPDATA%\Programs\Inno Setup 6\ISCC.exe" set "ISCC=%LOCALAPPDATA%\Programs\Inno Setup 6\ISCC.exe"
if "%ISCC%"=="" if exist "%ProgramFiles(x86)%\Inno Setup 6\ISCC.exe" set "ISCC=%ProgramFiles(x86)%\Inno Setup 6\ISCC.exe"
if "%ISCC%"=="" if exist "%ProgramFiles%\Inno Setup 6\ISCC.exe" set "ISCC=%ProgramFiles%\Inno Setup 6\ISCC.exe"
if "%ISCC%"=="" (
    echo.
    echo   Inno Setup 6.4 or later is required to compile the dark-mode setup.
    echo   Install it with: winget install --id JRSoftware.InnoSetup
    echo.
    exit /b 1
)

echo Compiling the online dark-mode setup wizard...
pushd "%~dp0"
"%ISCC%" /Qp "Alvoxa.iss"
set "ISCC_RESULT=%ERRORLEVEL%"
popd
if not "%ISCC_RESULT%"=="0" exit /b %ISCC_RESULT%

echo Compiling the offline dark-mode setup wizard...
pushd "%~dp0"
"%ISCC%" /Qp /DOffline "Alvoxa.iss"
set "ISCC_RESULT=%ERRORLEVEL%"
popd
if not "%ISCC_RESULT%"=="0" exit /b %ISCC_RESULT%

echo.
echo   Online installer:  installer\dist\Alvoxa-Setup-Online-v0.0.5.exe
echo   Offline installer: installer\dist\Alvoxa-Setup-Offline-v0.0.5.exe
echo   Full portable app: installer\dist\Alvoxa-Portable-v0.0.5.exe
echo.
endlocal
