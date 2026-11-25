using System;
using System.IO;
using System.Security.Cryptography;

namespace FolderTrail;

internal sealed record CheckBuildIdentity(string Version, string ApplicationSha256);
internal static class CheckBuild
{
    // A green report is useful only when it belongs to the binary being delivered.
    internal static CheckBuildIdentity Identity { get; } = ReadIdentity();
    private static CheckBuildIdentity ReadIdentity()
    {
        // Prefer the adjacent FolderTrail.dll (development/source-check builds); fall back to ProcessPath for single-file publishes.
        string candidate = Path.Combine(AppContext.BaseDirectory, "FolderTrail.dll");
        if (!File.Exists(candidate)) candidate = Environment.ProcessPath ?? "";
        if (string.IsNullOrEmpty(candidate) || !File.Exists(candidate)) return new(Program.Version, "");
        using var stream = File.OpenRead(candidate);
        return new(Program.Version, Convert.ToHexString(SHA256.HashData(stream)));
    }
}
