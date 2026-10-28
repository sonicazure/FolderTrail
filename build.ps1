param([switch]$Publish)
$ErrorActionPreference = 'Stop'
$projectRoot = $PSScriptRoot
$privateDotnet = Join-Path $projectRoot '.tools\dotnet\dotnet.exe'
if (-not (Test-Path -LiteralPath $privateDotnet)) { throw '缺少项目私有 .NET SDK，请先准备 .tools\dotnet。' }
$env:DOTNET_ROOT = Split-Path -Parent $privateDotnet
$env:DOTNET_CLI_HOME = Join-Path $projectRoot '.tools\cli-home'
$env:NUGET_PACKAGES = Join-Path $projectRoot '.tools\packages'
$env:NUGET_HTTP_CACHE_PATH = Join-Path $projectRoot '.tools\nuget-http-cache'
$env:NUGET_SCRATCH = Join-Path $projectRoot '.tools\nuget-scratch'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
New-Item -ItemType Directory -Path (Join-Path $projectRoot 'artifacts') -Force | Out-Null
& $privateDotnet run --project (Join-Path $projectRoot 'tests\FolderTrail.Checks\FolderTrail.Checks.csproj') -c Release --nologo | Tee-Object -FilePath (Join-Path $projectRoot 'artifacts\core-checks.log') | Out-Null
if ($LASTEXITCODE -ne 0) { throw '核心检查未通过。' }
Get-Content -LiteralPath (Join-Path $projectRoot 'artifacts\core-checks.log') -Tail 1
& $privateDotnet build (Join-Path $projectRoot 'src\FolderTrail.App\FolderTrail.App.csproj') -c Release --nologo
if ($LASTEXITCODE -ne 0) { throw '编译未通过。' }
if ($Publish) {
    $running = Get-Process -Name FolderTrail -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq (Join-Path $projectRoot 'app\FolderTrail.exe') }
    if ($running) { throw '径览还在运行。请从托盘退出径览，再更新 app 文件夹。' }
    & $privateDotnet publish (Join-Path $projectRoot 'src\FolderTrail.App\FolderTrail.App.csproj') -c Release -r win-x64 --self-contained true -o (Join-Path $projectRoot 'app') --nologo
    if ($LASTEXITCODE -ne 0) { throw '发布未完成。' }
}
