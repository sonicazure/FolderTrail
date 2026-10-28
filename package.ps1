param([string]$OutputDirectory = (Join-Path $PSScriptRoot 'artifacts'), [switch]$Verify)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$projectRoot = [System.IO.Path]::GetFullPath($PSScriptRoot)
$application = Join-Path $projectRoot 'app\FolderTrail.exe'
if (-not (Test-Path -LiteralPath $application)) { throw '请先运行 build.ps1 -Publish。' }
$version = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($application).ProductVersion.Split('+')[0]
$artifactRoot = Join-Path $projectRoot 'artifacts'
$packageWork = Join-Path $artifactRoot ('package-' + [Guid]::NewGuid().ToString('N'))
$packageDirectory = Join-Path $packageWork 'FolderTrail'
New-Item -ItemType Directory -Path $packageDirectory -Force | Out-Null
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
Get-ChildItem -LiteralPath (Join-Path $projectRoot 'app') -Force | Where-Object { $_.Name -ne 'data' -and $_.Extension -ne '.pdb' } | ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination $packageDirectory -Recurse -Force }
if ($Verify) {
    $checkProcess = Start-Process -FilePath (Join-Path $packageDirectory 'FolderTrail.exe') -ArgumentList '--interaction-check' -WindowStyle Hidden -PassThru -Wait
    $report = Join-Path $packageDirectory 'artifacts\interaction-checks.json'
    if (-not (Test-Path -LiteralPath $report)) { throw ('便携目录没有生成自己的验证报告；保留在 ' + $packageDirectory) }
    $checkResult = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
    if (-not $checkResult.isolatedFixtures -or -not $checkResult.root.StartsWith($packageDirectory + [System.IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { throw '便携目录使用了其他位置的测试资料。' }
    Copy-Item -LiteralPath $report -Destination (Join-Path $artifactRoot 'portable-interaction-checks.json') -Force
    if ($checkProcess.ExitCode -ne 0) { throw ('便携目录验证失败；保留在 ' + $packageDirectory) }
    foreach ($name in @('test-data', 'artifacts', 'data')) {
        $generated = [System.IO.Path]::GetFullPath((Join-Path $packageDirectory $name))
        if (-not $generated.StartsWith($packageDirectory + [System.IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { throw '临时数据清理范围无效。' }
        if (Test-Path -LiteralPath $generated) { Remove-Item -LiteralPath $generated -Recurse -Force }
    }
}
@'
径览 FolderTrail · 便携试用版

1. 将整个 FolderTrail 文件夹解压到你方便的位置，双击 FolderTrail.exe。
2. 先点“四层展开演示”：各层会逐一展开，可向不同方向折返。
3. 默认悬停 500 毫秒展开；在文件夹上停住长按 400 毫秒，看到粗箭头后拖动可选择方向。按住时跨到图标另一侧可立即改向。
4. 单击选择，双击或 Enter 用外部应用打开文件。打开文件后，再次进入原入口可恢复此前的层级和位置。
5. 手势中 Esc 取消手势；正常浏览中 Esc 或点击面板外部关闭整组，下次从第一层开始。
6. 可在设置里启用“桌面文件夹接入（试用）”。目前支持普通本地文件夹和文件夹快捷方式。

右键可复制、剪切、粘贴、重命名、新建文件夹、移到回收站和撤销。支持 Ctrl/Shift 多选及常用快捷键；Ctrl+Z 在本组面板内有效，关闭整组即清空历史。
拖动默认移动，Ctrl 可明确复制。复制粘贴按剪贴板的复制／剪切标记执行。文件操作采用 Windows 冲突和进度提示。
拖到条目边缘时，虚线表示实际插入位置，放下后保存手动排列顺序。拖到文件夹中央时表示移入其中。默认保留文件夹在前；每层“⋯ → 排序方式”可切回文件名等自动排序。Ctrl+Z 一并撤销该次文件操作与顺序变化。

关闭设置窗口会隐藏到托盘。更新或删除前，请从托盘或设置窗口选择“退出径览”。
程序自带运行环境；不需要安装 SDK，没有开机自启、全局热键或注册表集成。
设置、日志和撤销副本在 data 文件夹；测试资料在 test-data 文件夹，首次运行生成。删除其中的文件后不会在重启时重新出现；若整个测试资料根目录被删除，下次运行会重新建立示例。
不想继续试用时，先退出，删除可选的桌面测试入口，再删除整个 FolderTrail 文件夹即可。若向测试资料中放入了自己的文件，先取出。

目前没有搜索、缩略图和快速预览；网络、目录联接和云端占位内容尚未接入。
这是仍在打磨的试用原型，长按和跨应用拖动仍需结合你的实际使用继续验证。
'@ | Set-Content -LiteralPath (Join-Path $packageDirectory '开始使用.txt') -Encoding utf8
@{
    version = $version
    portable = $true
    includesUserSettingsOrLogs = $false
    executableSha256 = (Get-FileHash -LiteralPath (Join-Path $packageDirectory 'FolderTrail.exe') -Algorithm SHA256).Hash
    applicationSha256 = (Get-FileHash -LiteralPath (Join-Path $packageDirectory 'FolderTrail.dll') -Algorithm SHA256).Hash
} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $packageDirectory 'package.json') -Encoding utf8
$archive = Join-Path ([System.IO.Path]::GetFullPath($OutputDirectory)) ('FolderTrail-' + $version + '-portable.zip')
$temporaryArchive = $archive + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
[System.IO.Compression.ZipFile]::CreateFromDirectory($packageWork, $temporaryArchive, [System.IO.Compression.CompressionLevel]::Optimal, $false)
Move-Item -LiteralPath $temporaryArchive -Destination $archive -Force
$checkedWork = [System.IO.Path]::GetFullPath($packageWork)
if (-not $checkedWork.StartsWith($artifactRoot + [System.IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { throw '打包临时目录范围无效。' }
Remove-Item -LiteralPath $checkedWork -Recurse -Force
Get-Item -LiteralPath $archive | Select-Object FullName, Length
