@echo off
pushd "%~dp0"
dotnet pack -c Release
if errorlevel 1 (
  echo Package failed. Check errors above and increment the manifest version for an update.
  pause
  popd
  exit /b 1
)
start "" "%CD%\Packages"
popd
