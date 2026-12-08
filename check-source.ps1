param([ValidateSet('Window', 'Shell', 'Browse', 'Folder')][string]$Mode = 'Window')
$ErrorActionPreference = 'Stop'
# Compile and inherit the complete runtime environment from the supported entry point.
& (Join-Path $PSScriptRoot 'build.ps1')
if ($LASTEXITCODE -ne 0) { throw 'Source build failed.' }
$privateDotnet = Join-Path $PSScriptRoot '.tools\dotnet\dotnet.exe'
$usePrivateSdk = Test-Path -LiteralPath $privateDotnet
if ($usePrivateSdk) {
    $privateCli = Join-Path $PSScriptRoot '.tools\cli-home'
    if ($env:DOTNET_CLI_HOME -ne $privateCli -or $env:DOTNET_GENERATE_ASPNET_CERTIFICATE -ne 'false' -or $env:DOTNET_CLI_TELEMETRY_OPTOUT -ne '1') { throw 'Private build environment was not applied.' }
    $dotnetExe = $privateDotnet
}
else {
    $cmd = Get-Command dotnet -ErrorAction SilentlyContinue
    if (-not $cmd) { throw 'dotnet SDK not found on PATH.' }
    $dotnetExe = $cmd.Source
}
$compiledDirectory = Join-Path $PSScriptRoot 'src\FolderTrail.App\bin\Release\net10.0-windows'
$compiledDll = Join-Path $compiledDirectory 'FolderTrail.dll'
$checkMode = switch ($Mode) {
    'Window' { @{ Flag = '--interaction-check'; Report = 'interaction-checks.json' } }
    'Shell' { @{ Flag = '--shell-check'; Report = 'shell-checks.json' } }
    'Browse' { @{ Flag = '--browse-check'; Report = 'browse-checks.json' } }
    'Folder' { @{ Flag = '--folder-check'; Report = 'folder-checks.json' } }
}
$flag = $checkMode.Flag
$reportName = $checkMode.Report
$startedUtc = [DateTime]::UtcNow
$check = Start-Process -FilePath $dotnetExe -ArgumentList ('"' + $compiledDll + '" ' + $flag) -WindowStyle Hidden -PassThru -Wait
$reportPath = Join-Path $compiledDirectory ('artifacts\' + $reportName)
if (-not (Test-Path -LiteralPath $reportPath) -or (Get-Item -LiteralPath $reportPath).LastWriteTimeUtc -lt $startedUtc) { throw 'This source check did not produce a current report.' }
$report = Get-Content -LiteralPath $reportPath -Raw | ConvertFrom-Json
Copy-Item -LiteralPath $reportPath -Destination (Join-Path $PSScriptRoot ('artifacts\source-' + $reportName)) -Force
if ($check.ExitCode -ne 0 -or $report.error -or $report.checks.Count -eq 0 -or @($report.checks | Where-Object { -not $_.passed }).Count -gt 0) { throw ('Source checks failed; preserved at ' + $reportPath) }
$expectedHash = (Get-FileHash -LiteralPath $compiledDll -Algorithm SHA256).Hash
if ($report.build.ApplicationSha256 -ne $expectedHash) { throw 'Source check report belongs to another binary.' }
[pscustomobject]@{ Mode = $Mode; Checks = $report.checks.Count; Version = $report.build.Version; Report = $reportPath; PublishedAppChanged = $false }
