using System;
using System.IO;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace FolderTrail;

internal static class Paths
{
    private static readonly Channel<string> InputEvents = Channel.CreateBounded<string>(
        new BoundedChannelOptions(512) { SingleReader = true, FullMode = BoundedChannelFullMode.DropOldest });
    private static readonly Lazy<Task> InputWriter = new(() => Task.Run(WriteInputEventsAsync));

    internal static void TraceInput(string message)
    {
        _ = InputWriter.Value;
        InputEvents.Writer.TryWrite($"{DateTimeOffset.Now:O} {message}");
    }

    private static async Task WriteInputEventsAsync()
    {
        string path = Path.Combine(Data, "desktop-input.log");
        await foreach (string line in InputEvents.Reader.ReadAllAsync())
        {
            try
            {
                if (File.Exists(path) && new FileInfo(path).Length >= 512 * 1024)
                    File.Move(path, path + ".1", true);
                File.AppendAllText(path, line + Environment.NewLine);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    internal static string? CheckBase { get; set; }
    internal static string Data => Path.Combine(CheckBase ?? AppContext.BaseDirectory, "data");
    internal static string ProjectRoot
    {
        get => ResolveProjectRoot(AppContext.BaseDirectory);
    }
    internal static string ResolveProjectRoot(string baseDirectory)
    {
        var directory = new DirectoryInfo(baseDirectory);
        if (directory.Name.Equals("app", StringComparison.OrdinalIgnoreCase) && directory.Parent is { } parent && File.Exists(Path.Combine(parent.FullName, ".foldertrail-project"))) return parent.FullName;
        return directory.FullName;
    }
    internal static string DemoRoot => CheckBase == null ? Path.Combine(ProjectRoot, "test-data", "径览测试资料") : Path.Combine(CheckBase, "径览测试资料");
    internal static string DisplayName(string path)
    {
        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        return string.IsNullOrEmpty(name) ? Path.GetPathRoot(path) ?? path : name;
    }
    internal static void Log(string message)
    {
        try { Directory.CreateDirectory(Data); File.AppendAllText(Path.Combine(Data, "FolderTrail.log"), DateTimeOffset.Now.ToString("O") + " " + message + Environment.NewLine); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
    internal static void WriteAtomic(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(temporary, content); File.Move(temporary, path, true); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
