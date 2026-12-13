@echo off
rem 关掉游戏后再运行，否则 DLL 被占用
cd /d "%~dp0"
dotnet build -c Release
pause
