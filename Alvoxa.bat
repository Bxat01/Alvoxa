@echo off
setlocal
cd /d "%~dp0"

rem =====================================================================
rem  ALVOXA - one file that starts the whole thing.
rem
rem  The desktop window and the Python engine are two halves of one
rem  program: this launcher makes sure both halves are ready and then
rem  hands over.
rem
rem  What it does, in order:
rem
rem   1. finds Python 3.13            (the engine half)
rem   2. asks tools\launch_check.py what is missing: the Discord library,
rem      native screen-share support, the optional link resolver, and
rem      whether the window is older than the code in this folder
rem   3. installs only what is actually missing
rem   4. rebuilds the window only when a source file is newer than the
rem      exe (or when there is no exe at all), then starts it
rem
rem  Rebuilding is still the default whenever anything changed: a fixed
rem  bug must reach the screen.  But an unchanged project now starts
rem  straight away instead of compiling the same files again.
rem
rem  Set ALVOXA_REBUILD=1 before running to force a build anyway.
rem =====================================================================

echo.
echo   ALVOXA  -  engine + window, one project
echo   -----------------------------------------
echo.

set "PY=py -3.13"
%PY% -c "import sys" >nul 2>&1
if errorlevel 1 (
    set "PY=python"
    python -c "import sys" >nul 2>&1
    if errorlevel 1 (
        echo   Python was not found.
        echo.
        echo   Install Python 3.13 from https://www.python.org/downloads/
        echo   and tick "Add python.exe to PATH" while installing.
        echo.
        pause
        exit /b 1
    )
)

rem --- an old window cannot be replaced while it is running -------------
tasklist /fi "imagename eq Alvoxa.exe" 2>nul | find /i "Alvoxa.exe" >nul
if not errorlevel 1 (
    echo   Alvoxa is already running.
    echo.
    echo   Close the Alvoxa window first, then run this file again - the
    echo   launcher has to replace Alvoxa.exe with the freshly built one.
    echo.
    pause
    exit /b 1
)

set "EXE=%~dp0desktop\bin\Release\Alvoxa.exe"

call :probe

rem --- 1. the engine dependencies ---------------------------------------
if "%NEED_CORE%"=="0" goto :core_done
echo   Installing the engine and voice support - one time only...
echo.
%PY% -m pip install -r requirements.txt
if errorlevel 1 goto :engine_install_failed
call :probe
:core_done

if "%NEED_VOICE%"=="0" goto :voice_done
echo   Installing native voice support for screen sharing...
%PY% -m pip install --disable-pip-version-check --no-deps "discord-native-voice==0.1.1"
if errorlevel 1 (
    echo.
    echo   Screen-share support could not be installed.
    echo.
    pause
    exit /b 1
)
:voice_done

rem --- 2. yt-dlp: YouTube / Spotify / Apple links ----------------------
rem  Optional: local files and direct media URLs work without it.  It is
rem  what turns a YouTube or Spotify page into a stream the accounts can
rem  play, so install it quietly when it is missing.
if "%NEED_YTDLP%"=="0" goto :ytdlp_done
echo   Installing yt-dlp for music links - one time only...
%PY% -m pip install --quiet --disable-pip-version-check "yt-dlp>=2024.1.0" >nul 2>&1
if errorlevel 1 echo   yt-dlp could not be installed; local files still play.
:ytdlp_done

rem --- 3. the window: rebuild only when the code changed ----------------
if "%NEED_BUILD%"=="1" goto :build_window
echo   Window is up to date.
goto :start_app

:build_window
set "ALVOXA_QUIET=1"
call "%~dp0build.bat"
if errorlevel 1 (
    if not exist "%EXE%" (
        echo.
        echo   The build failed and there is no Alvoxa.exe to fall back to.
        echo.
        pause
        exit /b 1
    )
    echo.
    echo   The build failed. The Alvoxa.exe in bin\Release is an older
    echo   build - it will open, but without the newest changes.
    echo.
    choice /c YN /n /m "  Start the older build anyway? [Y/N] "
    if errorlevel 2 exit /b 1
)
if not exist "%EXE%" (
    echo.
    echo   Alvoxa.exe was not produced - see the messages above.
    echo.
    pause
    exit /b 1
)

rem  A build that raced an editor can leave an old copy beside it; remove it
rem  so there is only ever one exe to start.
if exist "%~dp0desktop\bin\Release\Alvoxa-new.exe" del /q "%~dp0desktop\bin\Release\Alvoxa-new.exe" >nul 2>&1

:start_app
echo.
echo   Starting Alvoxa - the engine starts with the window...
echo.
start "" "%EXE%"
endlocal
exit /b 0

rem =====================================================================
rem  probe - one short Python call fills in every NEED_* flag.
rem
rem  tools\launch_check.py prints "CORE=1 VOICE=1 YTDLP=1 BUILD=0".
rem  If it cannot run at all the safe answer is "install and build";
rem  starting a half-ready app is the one outcome worth avoiding.
rem =====================================================================
:probe
set "NEED_CORE=0"
set "NEED_VOICE=0"
set "NEED_YTDLP=0"
set "NEED_BUILD=0"
set "CHECK="
for /f "usebackq delims=" %%A in (`%PY% "%~dp0tools\launch_check.py" 2^>nul`) do set "CHECK=%%A"
if not defined CHECK set "CHECK=CORE=0 VOICE=1 YTDLP=1 BUILD=1"
echo %CHECK% | find /i "CORE=0" >nul && set "NEED_CORE=1"
echo %CHECK% | find /i "VOICE=0" >nul && set "NEED_VOICE=1"
echo %CHECK% | find /i "YTDLP=0" >nul && set "NEED_YTDLP=1"
echo %CHECK% | find /i "BUILD=1" >nul && set "NEED_BUILD=1"
if /i "%ALVOXA_REBUILD%"=="1" set "NEED_BUILD=1"
goto :eof

:engine_install_failed
echo.
echo   The install failed. Check your internet connection, then run:
echo.
echo       %PY% -m pip install -r requirements.txt
echo.
pause
exit /b 1
