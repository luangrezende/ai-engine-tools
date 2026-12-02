@echo off
rem Builds the app, worker and CLI together and, only if the build succeeds, closes the running version and opens the new one.
rem Builds into build-temp\run because the running app locks the DLLs in use; then copies to artifacts\app.
rem Force-closing is safe: SQLite uses WAL and an interrupted job returns to the queue through its lease.
setlocal
cd /d "%~dp0"
rem No trailing slash: "...\run\" makes robocopy read \" as an escaped quote.
set "STAGE=%~dp0build-temp\run"
set "APP=%~dp0artifacts\app"

echo Building...
for %%P in (AIEngineTools.Desktop AIEngineTools.Worker AIEngineTools.Cli) do (
  dotnet build src\%%P\%%P.csproj -c Debug -nologo -v quiet "-p:OutDir=%STAGE%\\"
  if errorlevel 1 (
    echo.
    echo The build of %%P failed. See the errors above. The running version was not closed.
    pause
    exit /b 1
  )
)

for %%E in (AIEngineTools.exe AIEngineTools.Worker.exe) do (
  rem Full path: with Git on PATH, "find" can be the Unix find and the process would never be closed.
  tasklist /FI "IMAGENAME eq %%E" 2>nul | "%SystemRoot%\System32\find.exe" /I "%%E" >nul
  if not errorlevel 1 (
    echo Closing %%E...
    taskkill /IM %%E /F >nul
    rem timeout fails without a console (redirected output); ping waits in any case until the process releases the DLLs.
    ping -n 3 127.0.0.1 >nul
  )
)

rem A binary still in use (aet.exe serving an MCP session keeps the shared DLLs open) cannot be overwritten, but
rem Windows lets it be renamed. Renaming every old binary first means the copy never mixes old and new DLLs;
rem the .old files are removed on the next run once nothing holds them.
if exist "%APP%" (
  del /Q "%APP%\*.old" >nul 2>&1
  for %%F in ("%APP%\*.exe" "%APP%\*.dll") do ren "%%~fF" "%%~nxF.old" >nul 2>&1
)

echo Copying the new version...
robocopy "%STAGE%" "%APP%" /E /R:3 /W:1 /NFL /NDL /NJH /NJS /NP
if errorlevel 8 (
  for %%F in ("%APP%\*.old") do if not exist "%APP%\%%~nF" ren "%%~fF" "%%~nF" >nul 2>&1
  echo.
  echo Could not copy to %APP%. See the robocopy error line above. The previous version was kept.
  pause
  exit /b 1
)

echo Opening AI Engine Tools...
start "" "%APP%\AIEngineTools.exe"
endlocal
