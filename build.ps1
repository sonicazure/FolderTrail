param(
    [switch]$Publish,
    [switch]$FrameworkDependent,
    [switch]$SideBySide
)
$ErrorActionPreference = 'Stop'
$projectRoot = $PSScriptRoot
$privateDotnet = Join-Path $projectRoot '.tools\dotnet\dotnet.exe'
$usePrivateSdk = Test-Path -LiteralPath $privateDotnet

$savedAppData = $env:APPDATA
if ($usePrivateSdk) {
    $dotnetExe = $privateDotnet
    $env:DOTNET_ROOT = Split-Path -Parent $privateDotnet
    $env:DOTNET_CLI_HOME = Join-Path $projectRoot '.tools\cli-home'
    $env:NUGET_PACKAGES = Join-Path $projectRoot '.tools\packages'
    $env:NUGET_HTTP_CACHE_PATH = Join-Path $projectRoot '.tools\nuget-http-cache'
    $env:NUGET_SCRATCH = Join-Path $projectRoot '.tools\nuget-scratch'
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    $env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
    $privateAppData = Join-Path $projectRoot '.tools\cli-home\AppData\Roaming'
    New-Item -ItemType Directory -Path (Join-Path $privateAppData 'NuGet') -Force | Out-Null
    $privateNuGetConfig = Join-Path $privateAppData 'NuGet\NuGet.Config'
    if (-not (Test-Path -LiteralPath $privateNuGetConfig)) {
        @'
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
  </packageSources>
</configuration>
'@ | Set-Content -LiteralPath $privateNuGetConfig -Encoding utf8
    }
    $env:APPDATA = $privateAppData
}
else {
    $cmd = Get-Command dotnet -ErrorAction SilentlyContinue
    if (-not $cmd) { throw '未找到 .NET 10 SDK（既无项目私有 .tools\dotnet，也未在 PATH 中找到全局 dotnet）。请先安装 .NET 10 SDK。' }
    $dotnetExe = $cmd.Source
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    $env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
}

New-Item -ItemType Directory -Path (Join-Path $projectRoot 'artifacts') -Force | Out-Null
try {
    & $dotnetExe run --project (Join-Path $projectRoot 'tests\FolderTrail.Checks\FolderTrail.Checks.csproj') -c Release --nologo | Tee-Object -FilePath (Join-Path $projectRoot 'artifacts\core-checks.log') | Out-Null
    if ($LASTEXITCODE -ne 0) { throw '核心检查未通过。' }
    Get-Content -LiteralPath (Join-Path $projectRoot 'artifacts\core-checks.log') -Tail 1
    & $dotnetExe build (Join-Path $projectRoot 'src\FolderTrail.App\FolderTrail.App.csproj') -c Release --nologo
    if ($LASTEXITCODE -ne 0) { throw '编译未通过。' }
    if ($Publish) {
        $appDir = if ($SideBySide) {
            # A fresh portable directory for checking a fix while the installed copy is in use.
            Join-Path $projectRoot ('artifacts\portable-' + [Guid]::NewGuid().ToString('N'))
        } else { Join-Path $projectRoot 'app' }
        $running = Get-Process -Name FolderTrail -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq (Join-Path $appDir 'FolderTrail.exe') }
        if ($running) { throw '径览还在运行。请从托盘退出径览，再更新 app 文件夹。' }
        if ((Test-Path -LiteralPath $appDir) -and
            ((Get-Item -LiteralPath $appDir -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "The publish directory is a reparse point: $appDir"
        }
        $artifactRoot = [IO.Path]::GetFullPath((Join-Path $projectRoot 'artifacts'))
        $staging = Join-Path $artifactRoot ('publish-' + [Guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $staging | Out-Null
        $selfContained = if ($FrameworkDependent) { 'false' } else { 'true' }
        $publishArgs = @(
            'publish', (Join-Path $projectRoot 'src\FolderTrail.App\FolderTrail.App.csproj'),
            '-c', 'Release',
            '-r', 'win-x64',
            '--self-contained', $selfContained,
            '-p:PublishSingleFile=true',
            '-p:EnableSingleFileAnalyzer=false',
            '-p:DebugType=none',
            '-p:DebugSymbols=false',
            '-o', $staging,
            '--nologo'
        )
        if (-not $FrameworkDependent) {
            $publishArgs += '-p:IncludeNativeLibrariesForSelfExtract=true'
            $publishArgs += '-p:EnableCompressionInSingleFile=true'
        }
        try {
            & $dotnetExe @publishArgs
            if ($LASTEXITCODE -ne 0) { throw '发布未完成。' }
            $built = @(Get-ChildItem -LiteralPath $staging -File -Recurse)
            $stagedExe = Join-Path $staging 'FolderTrail.exe'
            if ($built.Count -ne 1 -or $built[0].FullName -ne $stagedExe -or $built[0].Length -eq 0) {
                throw "Publish did not produce a standalone FolderTrail.exe: $staging"
            }

            New-Item -ItemType Directory -Path $appDir -Force | Out-Null
            $target = Join-Path $appDir 'FolderTrail.exe'
            $running = Get-Process -Name FolderTrail -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $target }
            if ($running) { throw "Exit the running copy before replacing $target." }
            if (Test-Path -LiteralPath $target) {
                [IO.File]::Replace($stagedExe, $target, [NullString]::Value, $true)
            } else {
                [IO.File]::Move($stagedExe, $target)
            }
            Get-Item -LiteralPath $target | Select-Object FullName, Length
        }
        finally {
            $checkedStaging = [IO.Path]::GetFullPath($staging)
            if ($checkedStaging.StartsWith($artifactRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) -and
                (Test-Path -LiteralPath $checkedStaging)) {
                try { Remove-Item -LiteralPath $checkedStaging -Recurse -Force }
                catch { Write-Warning "Could not remove temporary publish files at $checkedStaging. $($_.Exception.Message)" }
            }
        }
        # Source checks continue to use the framework build without a runtime identifier.
        $sourceBins = [IO.Path]::GetFullPath((Join-Path $projectRoot 'src\FolderTrail.App\bin\Release\net10.0-windows'))
        $publishIntermediate = [IO.Path]::GetFullPath((Join-Path $sourceBins 'win-x64'))
        if ($publishIntermediate.StartsWith($sourceBins + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) -and
            (Test-Path -LiteralPath $publishIntermediate)) {
            Remove-Item -LiteralPath $publishIntermediate -Recurse -Force
        }
    }
}
finally {
    if ($usePrivateSdk) {
        $env:APPDATA = $savedAppData
    }
}
