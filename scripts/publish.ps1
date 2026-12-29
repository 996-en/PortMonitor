@echo off
chcp 65001 >nul
setlocal

dotnet publish src\PortMonitor\PortMonitor.csproj ^
  -c Release ^
  -r win-x64 ^
  --self-contained true ^
  -p:PublishSingleFile=true ^
  -p:IncludeNativeLibrariesForSelfExtract=true ^
  -p:DebugType=None ^
  -p:DebugSymbols=false ^
  -o publish

if errorlevel 1 exit /b 1

set ISCC="C:\Program Files (x86)\Inno Setup 6\ISCC.exe"
if exist %ISCC% (
  %ISCC% installer\setup.iss
) else (
  echo 未找到 Inno Setup，发布文件位于 .\publish 目录
)

endlocal
