@echo off
setlocal
cd /d "%~dp0"

rem =====================================================================
rem  Alvoxa - one file that starts the whole thing.
rem
rem  The desktop window and the Python engine are two halves of one
rem  program: this launcher makes sure both halves are ready and then
rem  hands over. Double-click it and walk away.
rem
rem  What it does, in order:
rem
rem   1. finds Python 3.13           (the engine half)
rem   2. makes sure discord.py-self  (the engine's one library) is there
rem   3. builds the window if needed (the UI half)
rem   4. starts the window, which brings the engine up with it
rem
rem  Nothing fails silently. If a step cannot be done you get the reason
rem  on screen and a pause, instead of a window that flashes and dies.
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

rem --- 1. the engine's one dependency -----------------------------------
%PY% -c "import discord, davey" >nul 2>&1
if errorlevel 1 (
    echo   Installing discord.py-self with voice support - one time only...
    echo.
    %PY% -m pip install "discord.py-self[voice]>=2.1.0"
    if errorlevel 1 (
        echo.
        echo   The install failed. Check your internet connection, then run:
        echo.
        echo       %PY% -m pip install "discord.py-self[voice]"
        echo.
        pause
        exit /b 1
    )
)

rem --- 2. the window ----------------------------------------------------
set "EXE=%~dp0desktop\bin\Release\Alvoxa.exe"

if not exist "%EXE%" (
    echo   The window has not been built yet - building it now...
    echo.
    call "%~dp0build.bat"
    if not exist "%EXE%" (
        echo.
        echo   Alvoxa.exe was not produced - see the messages above.
        echo.
        pause
        exit /b 1
    )
)

echo   Starting Alvoxa - the engine starts with the window...
echo.
start "" "%EXE%"

endlocal
