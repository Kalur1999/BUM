@echo off
rem Starts Unturned without BattlEye so BetterUnturnedMaps can load. Steam must be running.
rem Lives in Unturned\Modules\BetterUnturnedMaps, so the game is two folders up.
set "GAME=%~dp0..\..\Unturned.exe"
if not exist "%GAME%" (
  echo Could not find Unturned.exe next to the Modules folder.
  echo Put this BetterUnturnedMaps folder inside Unturned\Modules first.
  pause
  exit /b 1
)
start "" /D "%~dp0..\.." "%GAME%"
