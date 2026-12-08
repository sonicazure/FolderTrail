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
        // A bundled assembly has no location. Hash the host in that case.
        string candidate = typeof(Program).Assembly.Location;
        if (string.IsNullOrEmpty(candidate)) candidate = Environment.ProcessPath ?? "";
        if (string.IsNullOrEmpty(candidate) || !File.Exists(candidate)) return new(Program.Version, "");
        using var stream = File.OpenRead(candidate);
        return new(Program.Version, Convert.ToHexString(SHA256.HashData(stream)));
    }
}
