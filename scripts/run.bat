@echo off
setlocal EnableExtensions EnableDelayedExpansion

set "SCRIPTS_DIR=%~dp0"
set "SELF_NAME=%~nx0"
set "REPO_ROOT=%SCRIPTS_DIR%.."
set "SHOULD_EXIT=0"
set "EMPTY_STREAK=0"
set "LAST_TIME="

pushd "%REPO_ROOT%" >nul 2>&1

if not "%~1"=="" (
    set "INPUT=%*"
    call :dispatch
    set "RC=!ERRORLEVEL!"
    popd >nul 2>&1
    exit /b !RC!
)

echo.
echo ============================================================
echo   Meloberry Scripts REPL
echo ============================================================
call :list_scripts
echo.
echo Type a script name (with optional args), 'help', 'list', or 'exit'.

:repl
echo.
set "INPUT="
set /p "INPUT=scripts> "
if "!INPUT!"=="" (
    set "CUR_SEC=!TIME:~0,8!"
    if "!CUR_SEC!"=="!LAST_TIME!" (
        set /a EMPTY_STREAK+=1
        if !EMPTY_STREAK! GEQ 10 goto :done
    ) else (
        set "EMPTY_STREAK=1"
        set "LAST_TIME=!CUR_SEC!"
    )
    goto :repl
)
set "EMPTY_STREAK=0"

call :dispatch
if "!SHOULD_EXIT!"=="1" goto :done
goto :repl

:done
popd >nul 2>&1
exit /b 0

:dispatch
set "CMD="
set "ARGS="
for /f "tokens=1,* delims= " %%A in ("!INPUT!") do (
    set "CMD=%%A"
    set "ARGS=%%B"
)
if not defined CMD exit /b 0

set "CMD=!CMD:"=!"
if "!CMD!"=="" exit /b 0

if /i "!CMD!"=="exit" (
    set "SHOULD_EXIT=1"
    exit /b 0
)
if /i "!CMD!"=="quit" (
    set "SHOULD_EXIT=1"
    exit /b 0
)
if /i "!CMD!"=="q" (
    set "SHOULD_EXIT=1"
    exit /b 0
)
if /i "!CMD!"=="help" (
    call :show_help
    exit /b 0
)
if /i "!CMD!"=="?" (
    call :show_help
    exit /b 0
)
if /i "!CMD!"=="list" (
    call :list_scripts
    exit /b 0
)
if /i "!CMD!"=="ls" (
    call :list_scripts
    exit /b 0
)
if /i "!CMD!"=="cls" (
    cls
    exit /b 0
)
if /i "!CMD!"=="clear" (
    cls
    exit /b 0
)

if /i "!CMD!"=="test" set "CMD=test-builds"
if /i "!CMD!"=="tb" set "CMD=test-builds"
if /i "!CMD!"=="installers" set "CMD=build-installers"
if /i "!CMD!"=="close" set "CMD=closing"
if /i "!CMD!"=="chgver" set "CMD=change-version"
if /i "!CMD!"=="chkver" set "CMD=test-version"
if /i "!CMD!"=="relnotes" set "CMD=release-notes"
if /i "!CMD!"=="probe-var" set "CMD=probe-codebase-var"
if /i "!CMD!"=="pvar" set "CMD=probe-codebase-var"
if /i "!CMD!"=="probe-rel" set "CMD=probe-codebase-relationship"
if /i "!CMD!"=="prel" set "CMD=probe-codebase-relationship"
if /i "!CMD!"=="subsync" set "CMD=sync-submodule"

set "TARGET_PATH="
set "TARGET_EXT="

if exist "%SCRIPTS_DIR%!CMD!.ps1" (
    set "TARGET_PATH=%SCRIPTS_DIR%!CMD!.ps1"
    set "TARGET_EXT=.ps1"
) else if exist "%SCRIPTS_DIR%!CMD!.bat" (
    if /i not "!CMD!.bat"=="%SELF_NAME%" (
        set "TARGET_PATH=%SCRIPTS_DIR%!CMD!.bat"
        set "TARGET_EXT=.bat"
    )
) else if exist "%SCRIPTS_DIR%!CMD!.cmd" (
    set "TARGET_PATH=%SCRIPTS_DIR%!CMD!.cmd"
    set "TARGET_EXT=.cmd"
)

if not defined TARGET_PATH if exist "%SCRIPTS_DIR%!CMD!" (
    for %%F in ("%SCRIPTS_DIR%!CMD!") do (
        if /i not "%%~nxF"=="%SELF_NAME%" (
            if /i "%%~xF"==".ps1" (
                set "TARGET_PATH=%%~fF"
                set "TARGET_EXT=.ps1"
            ) else if /i "%%~xF"==".bat" (
                set "TARGET_PATH=%%~fF"
                set "TARGET_EXT=.bat"
            ) else if /i "%%~xF"==".cmd" (
                set "TARGET_PATH=%%~fF"
                set "TARGET_EXT=.cmd"
            )
        )
    )
)

if not defined TARGET_PATH (
    if exist "%SCRIPTS_DIR%!CMD!-all.ps1" (
        set "TARGET_PATH=%SCRIPTS_DIR%!CMD!-all.ps1"
        set "TARGET_EXT=.ps1"
    ) else if exist "%SCRIPTS_DIR%!CMD!-all.bat" (
        if /i not "!CMD!-all.bat"=="%SELF_NAME%" (
            set "TARGET_PATH=%SCRIPTS_DIR%!CMD!-all.bat"
            set "TARGET_EXT=.bat"
        )
    ) else if exist "%SCRIPTS_DIR%!CMD!-all.cmd" (
        set "TARGET_PATH=%SCRIPTS_DIR%!CMD!-all.cmd"
        set "TARGET_EXT=.cmd"
    )
)

if not defined TARGET_PATH (
    set /a MATCH_COUNT=0
    set "MATCH_LIST="
    for %%E in (ps1 bat cmd) do (
        for %%F in ("%SCRIPTS_DIR%!CMD!*.%%E") do (
            if exist "%%~fF" if /i not "%%~nxF"=="%SELF_NAME%" (
                set /a MATCH_COUNT+=1
                set "TARGET_PATH=%%~fF"
                set "TARGET_EXT=%%~xF"
                if defined MATCH_LIST (
                    set "MATCH_LIST=!MATCH_LIST!, %%~nF"
                ) else (
                    set "MATCH_LIST=%%~nF"
                )
            )
        )
    )
    if !MATCH_COUNT! GTR 1 (
        echo Ambiguous script name "!CMD!". Matches: !MATCH_LIST!
        exit /b 1
    )
    if !MATCH_COUNT! EQU 0 (
        set "TARGET_PATH="
    )
)

if not defined TARGET_PATH (
    echo Unknown script or command: "!CMD!". Type 'list' or 'help'.
    exit /b 1
)

for %%F in ("!TARGET_PATH!") do set "TARGET_NAME=%%~nxF"
echo.
echo [run] !TARGET_NAME! !ARGS!

if /i "!TARGET_EXT!"==".ps1" (
    powershell -NoProfile -ExecutionPolicy Bypass -File "!TARGET_PATH!" !ARGS!
    set "RC=!ERRORLEVEL!"
) else (
    call "!TARGET_PATH!" !ARGS!
    set "RC=!ERRORLEVEL!"
)

echo.
if !RC! EQU 0 (
    echo [ok] !TARGET_NAME! completed ^(exit code 0^).
) else (
    echo [failed] !TARGET_NAME! exited with code !RC!.
)
exit /b !RC!

:list_scripts
echo.
echo Available scripts in scripts\:
for %%E in (ps1 bat cmd) do (
    for %%F in ("%SCRIPTS_DIR%*.%%E") do (
        if exist "%%~fF" if /i not "%%~nxF"=="%SELF_NAME%" (
            set "BASE=%%~nF"
            set "SIMPLE=!BASE!"
            if /i "!BASE:~-4!"=="-all" set "SIMPLE=!BASE:~0,-4!"
            set "EXTRA="
            if /i "!BASE!"=="build" set "EXTRA= (<debug|release> [-Target all^|meloberry^|melomg] [-MinifyWebAssets])"
            if /i "!BASE!"=="test-builds" set "EXTRA= (<debug|release> [-Target all^|meloberry^|melomg^|unit^|cli^|gui^|arch] [-NoBuild] [-Filter ...] [-SmokeTest], aliases: test, tb)"
            if /i "!BASE!"=="verify-all" set "EXTRA= ([-Configuration Debug|Release] [-NoBuild] [-SkipSubmoduleCheck] [-MinifyWebAssets] [-SmokeTest])"
            if /i "!BASE!"=="publish-all" set "EXTRA= ([-SkipMeloberry] [-SkipMelomg] [-PruneLegacyArtifacts])"
            if /i "!BASE!"=="build-installers" set "EXTRA= ([-SkipPublish] [-SkipMeloberry] [-SkipMelomg], alias: installers)"
            if /i "!BASE!"=="change-version" set "EXTRA= (<meloberry|melomg> <X.Y.Z> [--force], alias: chgver)"
            if /i "!BASE!"=="test-version" set "EXTRA= ([--json], alias: chkver)"
            if /i "!BASE!"=="release-notes" set "EXTRA= ([-Target meloberry^|melomg], alias: relnotes)"
            if /i "!BASE!"=="probe-codebase-var" set "EXTRA= ([-Target all^|domain^|application^|infrastructure^|cli^|gui^|melomg] [--json], alias: pvar)"
            if /i "!BASE!"=="probe-codebase-relationship" set "EXTRA= ([-Target ...] [-Focus Type] [-Format flowchart^|classDiagram], alias: prel)"
            if /i "!BASE!"=="sync-submodule" set "EXTRA= ([--skip-tests] [--json], alias: subsync)"
            if /i "!BASE!"=="closing" set "EXTRA= (alias: close)"
            echo   !SIMPLE! -^> %%~nxF!EXTRA!
        )
    )
)
exit /b 0

:show_help
echo.
echo Meloberry Scripts REPL Help
echo   ^<name^> [args...]   Run a script by simple name, full name, or unique prefix
echo   list ^| ls          List available scripts in scripts\
echo   cls  ^| clear       Clear the screen
echo   help ^| ?           Show this help message
echo   exit ^| quit ^| q    Exit the REPL
echo.
echo Examples:
echo   build debug
echo   build release
echo   test debug
echo   test release -Target melomg
echo   verify
echo   verify -Configuration Release -NoBuild
echo   publish -PruneLegacyArtifacts
echo   installers -SkipPublish
echo   closing -WhatIf
call :list_scripts
exit /b 0
