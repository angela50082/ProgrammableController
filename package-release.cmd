@echo off
setlocal
cd /d "%~dp0"

echo === [1/3] build Release ===
dotnet build "Source\ProgrammableController.csproj" -c Release
if errorlevel 1 goto :fail

echo === [2/3] sync runtime to dist\ProgrammableController ===
if not exist "dist\ProgrammableController\Windows\net8.0" mkdir "dist\ProgrammableController\Windows\net8.0"
copy /Y "Windows\net8.0\ProgrammableController.dll" "dist\ProgrammableController\Windows\net8.0\" >nul
copy /Y "Windows\net8.0\ProgrammableController.deps.json" "dist\ProgrammableController\Windows\net8.0\" >nul
if errorlevel 1 goto :fail

echo === [3/3] done ===
echo Release package: %CD%\dist\ProgrammableController

if /I "%~1"=="stage" (
  echo === mirror to LocalMods\ProgrammableControllerRelease ===
  robocopy "dist\ProgrammableController" "%~dp0..\ProgrammableControllerRelease" /MIR /NFL /NDL /NJH /NJS /NP >nul
  if errorlevel 8 goto :fail
  echo Staged: %~dp0..\ProgrammableControllerRelease
)

echo.
echo Tip: close Barotrauma before running this, otherwise Windows\net8.0\ProgrammableController.dll is locked.
exit /b 0

:fail
echo.
echo FAILED. Make sure the game is closed and the .NET 8 SDK is installed.
exit /b 1
