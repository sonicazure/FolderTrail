using System;
using System.IO;

namespace FolderTrail;

internal static class Demo
{
    internal const string ShortcutName = "FolderTrail 测试入口";
    internal static void Ensure()
    {
        string root = Paths.DemoRoot;
        Directory.CreateDirectory(root);
        string marker = Path.Combine(root, ".foldertrail-seeded");
        if (File.Exists(marker)) return;
        string[] branches = ["01 项目资料/01 研究计划/01 第一轮材料", "01 项目资料/01 研究计划/02 第二轮材料", "01 项目资料/02 参考资料/01 文献摘录", "02 阅读与笔记/01 待读/01 本周"];
        foreach (string branch in branches)
        {
            string directory = Path.Combine(root, branch.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(directory);
            Seed(directory, 24);
        }
        Seed(root, 28);
        Seed(Path.Combine(root, "01 项目资料"), 22);
        Seed(Path.Combine(root, "01 项目资料", "01 研究计划"), 22);
        WriteIfMissing(Path.Combine(root, "使用说明.txt"), "这些是 FolderTrail 专用测试文件。\r\n可测试四层展开、定向拖动、滚动、状态恢复，以及复制、移动、回收站、重命名和撤销。\r\n测试资料只在首次运行时生成；删除的测试文件不会在重启后重新出现。\r\n");
        File.WriteAllText(marker, "FolderTrail demo seeded once.\r\n");
        File.SetAttributes(marker, FileAttributes.Hidden);
    }
    private static void Seed(string directory, int count)
    {
        Directory.CreateDirectory(directory);
        for (int index = 1; index <= count; index++)
            WriteIfMissing(Path.Combine(directory, $"材料 {index:00} — 目录浏览与位置保留测试.txt"), $"FolderTrail 测试资料 {index:00}\r\n当前目录：{directory}\r\n这是自动生成的独立测试文件，不包含你的原始资料。\r\n");
        WriteIfMissing(Path.Combine(directory, "这是一份文件名比较长的示例文档，用来观察单行省略以及悬停查看完整文件名的效果.txt"), "用于验证完整文件名提示。\r\n");
    }
    private static void WriteIfMissing(string path, string text) { if (!File.Exists(path)) File.WriteAllText(path, text); }
    internal static bool IsAllowed(string path)
    {
        if (!Path.IsPathFullyQualified(path)) return false;
        string root = Path.GetFullPath(Paths.DemoRoot).TrimEnd(Path.DirectorySeparatorChar);
        string full = Path.GetFullPath(path);
        if (!full.Equals(root, StringComparison.OrdinalIgnoreCase) && !full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return false;
        return AccessPolicy.IsPlainLocalPath(full);
    }
    internal static string CreateShortcut(string? directory = null)
    {
        directory ??= Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        string shortcutPath;
        for (int index = 1; ; index++)
        {
            shortcutPath = Path.Combine(directory, ShortcutName + (index == 1 ? "" : $" ({index})") + ".lnk");
            if (!File.Exists(shortcutPath) && !Directory.Exists(shortcutPath)) break;
            if (!File.Exists(shortcutPath) || (File.GetAttributes(shortcutPath) & FileAttributes.ReparsePoint) != 0) continue;
            if (ShellLinks.TryRead(shortcutPath, out var existing) && existing.Description == "FolderTrail 专用测试目录") break;
        }
        ShellLinks.Create(shortcutPath, Paths.DemoRoot, "FolderTrail 专用测试目录", Paths.DemoRoot);
        return shortcutPath;
    }
}
