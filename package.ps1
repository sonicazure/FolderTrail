param([string]$OutputDirectory = (Join-Path $PSScriptRoot 'artifacts'), [switch]$Verify, [string]$Flavor = 'portable')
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
FolderTrail · 径览 (Portable)
=============================

[中文快速上手]
1. 解压整个 FolderTrail 文件夹到任意本地目录，双击运行 FolderTrail.exe。
2. 首次启动会打开设置窗口：可在「常规」页选择视图、主题与界面语言（内置 10 种主流语言，默认跟随系统）。关闭设置窗口后程序静默驻留系统托盘。
3. 在 Windows 桌面上的任意本地文件夹或文件夹快捷方式上，按住鼠标右键（可在设置中改为中键或双键）向任意方向滑动并松手，即可展开第一层面板。
4. 面板内高频操作：
   - 悬停子文件夹自动向侧方级联展开；右键按住子文件夹拖动可手动指定展开方向。
   - 悬停文件按 Space 或鼠标中键触发轻掠速览（图片、文本、PDF/Office 原生预览、缩略图），点击右上角图钉可钉为可拖拽/缩放的独立预览小窗。
   - 直接打字即可即时筛选当前文件夹（支持中文拼音首字母）。
   - 左键拖动标题栏可调整面板展开方向；点右上角图钉（或 Ctrl+P）可在「钉在桌面 / 全局置顶 / 取消固定」间切换。
   - 拖拽条目边缘可保存手动排列顺序；支持复制/剪切/粘贴/F2 原位重命名/新建文件夹/回收站删除，以及 Ctrl+Z 撤销（含排序变化）。
   - Backspace 收起最深一层；Esc 取消手势、关闭速览、清空筛选或收起面板；Alt+Space 启用全局复径（可在设置开启）。
5. 绿色便携与卸载：
   - 零注册表写入；设置、手动排序与日志均保存在同目录 data/ 中。
   - 如开启了「开机静默自启」，仅在当前用户 Startup 目录放入快捷方式，关闭即自动删除。
   - 卸载时只需从托盘退出程序并删除整个 FolderTrail 文件夹。

[Quick Start (English)]
1. Extract the FolderTrail folder anywhere locally and launch FolderTrail.exe.
2. Pick your view, theme, and interface language (10 languages built in, follows Windows by default) in Settings. Closing Settings keeps FolderTrail running silently in the system tray.
3. Right-click and drag (or middle-click drag, configurable) any local folder or folder shortcut on your Windows desktop in any direction, then release to expand level 1.
4. Essentials:
   - Hover subfolders to cascade; right-drag a subfolder to choose its expand direction; drag any panel title bar to redirect it.
   - Hover any file and press Space (or middle-click) for Quick Preview (images, text, native PDF/Office, thumbnails), and pin previews as floating desktop windows.
   - Just start typing to filter items instantly; drag items to save custom manual order; F2 inline rename; Ctrl+Z undo (including manual order changes).
   - 100% portable, zero registry writes. Settings live in ./data/. To uninstall, quit from the tray and delete this folder.
'@ | Set-Content -LiteralPath (Join-Path $packageDirectory 'README-QuickStart.txt') -Encoding utf8
$exeHash = (Get-FileHash -LiteralPath (Join-Path $packageDirectory 'FolderTrail.exe') -Algorithm SHA256).Hash
$dllPath = Join-Path $packageDirectory 'FolderTrail.dll'
$appHash = if (Test-Path -LiteralPath $dllPath) { (Get-FileHash -LiteralPath $dllPath -Algorithm SHA256).Hash } else { $exeHash }
@{
    version = $version
    flavor = $Flavor
    portable = $true
    singleFile = (-not (Test-Path -LiteralPath $dllPath))
    includesUserSettingsOrLogs = $false
    executableSha256 = $exeHash
    applicationSha256 = $appHash
} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $packageDirectory 'package.json') -Encoding utf8
$archive = Join-Path ([System.IO.Path]::GetFullPath($OutputDirectory)) ('FolderTrail-' + $version + '-' + $Flavor + '.zip')
$temporaryArchive = $archive + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
[System.IO.Compression.ZipFile]::CreateFromDirectory($packageWork, $temporaryArchive, [System.IO.Compression.CompressionLevel]::Optimal, $false)
Move-Item -LiteralPath $temporaryArchive -Destination $archive -Force
$checkedWork = [System.IO.Path]::GetFullPath($packageWork)
if (-not $checkedWork.StartsWith($artifactRoot + [System.IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { throw '打包临时目录范围无效。' }
Remove-Item -LiteralPath $checkedWork -Recurse -Force
Get-Item -LiteralPath $archive | Select-Object FullName, Length
