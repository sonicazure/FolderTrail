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
        using var stream = File.OpenRead(typeof(Program).Assembly.Location);
        return new(Program.Version, Convert.ToHexString(SHA256.HashData(stream)));
    }
}
