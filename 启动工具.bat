@echo off
chcp 65001 >nul
cd /d "%~dp0"
if exist "dist\ItTakesOneController.exe" (
    start "" "dist\ItTakesOneController.exe"
    exit /b 0
)
echo 未找到 dist\ItTakesOneController.exe，正在自动构建...
dotnet publish "src\ItTakesOneController\ItTakesOneController.csproj" -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o "dist"
if errorlevel 1 (
    pause
    exit /b 1
)
start "" "dist\ItTakesOneController.exe"
