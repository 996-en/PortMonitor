$projectRoot = Split-Path -Parent $PSScriptRoot
$projectPath = Join-Path $projectRoot 'src\PortMonitor.csproj'
$publishDir = Join-Path $projectRoot 'publish'
$setupIss = Join-Path $projectRoot 'installer\setup.iss'

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
  [Console]::Error.WriteLine('找不到 dotnet 命令，请确认已安装 .NET SDK 并加入 PATH。')
  exit 1
}

& dotnet publish $projectPath `
  -c Release `
  -r win-x64 `
  --self-contained true `
  -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:DebugType=None `
  -p:DebugSymbols=false `
  -o $publishDir
$publishExitCode = $LASTEXITCODE
if ($publishExitCode -ne 0) {
  [Console]::Error.WriteLine("dotnet publish 失败，退出码：$publishExitCode")
  exit $publishExitCode
}

$isccPath = Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'
if (Test-Path -LiteralPath $isccPath -PathType Leaf) {
  & $isccPath $setupIss
  $isccExitCode = $LASTEXITCODE
  if ($isccExitCode -ne 0) {
    [Console]::Error.WriteLine("Inno Setup 编译失败，退出码：$isccExitCode")
    exit $isccExitCode
  }
} else {
  Write-Host "未找到 Inno Setup，发布文件位于 $publishDir 目录"
}
