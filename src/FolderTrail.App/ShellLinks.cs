using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace FolderTrail;

internal readonly record struct ShortcutData(string TargetPath, string Description);

internal static class ShellLinks
{
    private static readonly Guid ShellLinkClsid = new("00021401-0000-0000-C000-000000000046");
    private const uint StgmRead = 0x00000000;
    private const uint SlgpRawPath = 0x00000004;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool SHGetPathFromIDListEx(nint pidl, StringBuilder path, uint maxChars, uint flags);

    internal static bool TryRead(string linkPath, out ShortcutData data)
    {
        data = default;
        if (string.IsNullOrWhiteSpace(linkPath) || !File.Exists(linkPath)) return false;
        object? comObject = null;
        nint pidl = 0;
        try
        {
            var type = Type.GetTypeFromCLSID(ShellLinkClsid);
            if (type == null) return false;
            comObject = Activator.CreateInstance(type);
            if (comObject is not IShellLinkW link || comObject is not IPersistFile file) return false;
            int hr = file.Load(linkPath, StgmRead);
            if (hr < 0) return false;

            var targetBuffer = new StringBuilder(1024);
            string target = "";
            if (link.GetPath(targetBuffer, targetBuffer.Capacity, 0, SlgpRawPath) == 0 && targetBuffer.Length > 0)
            {
                target = targetBuffer.ToString();
            }
            else
            {
                targetBuffer.Clear();
                if (link.GetPath(targetBuffer, targetBuffer.Capacity, 0, 0) == 0 && targetBuffer.Length > 0)
                    target = targetBuffer.ToString();
            }

            if (string.IsNullOrWhiteSpace(target) && link.GetIDList(out pidl) == 0 && pidl != 0)
            {
                var idPath = new StringBuilder(1024);
                if (SHGetPathFromIDListEx(pidl, idPath, (uint)idPath.Capacity, 0) && idPath.Length > 0)
                    target = idPath.ToString();
            }

            if (!string.IsNullOrWhiteSpace(target))
                target = Environment.ExpandEnvironmentVariables(target.Trim());

            var descriptionBuffer = new StringBuilder(1024);
            string description = link.GetDescription(descriptionBuffer, descriptionBuffer.Capacity) == 0
                ? descriptionBuffer.ToString()
                : "";

            data = new(target, description);
            return true;
        }
        catch (Exception error) when (error is COMException or IOException or ArgumentException or UnauthorizedAccessException)
        {
            Paths.Log("ShellLink read: " + error.Message);
            return false;
        }
        finally
        {
            if (pidl != 0) Marshal.FreeCoTaskMem(pidl);
            if (comObject != null) Marshal.FinalReleaseComObject(comObject);
        }
    }

    internal static void Create(string linkPath, string targetPath, string description = "", string? workingDirectory = null, string? arguments = null)
    {
        object? comObject = null;
        try
        {
            var type = Type.GetTypeFromCLSID(ShellLinkClsid) ?? throw new InvalidOperationException(I18n.T("error.shellLinkCreateFailed"));
            comObject = Activator.CreateInstance(type) ?? throw new InvalidOperationException(I18n.T("error.shellLinkInitFailed"));
            var link = (IShellLinkW)comObject;
            var file = (IPersistFile)comObject;
            Marshal.ThrowExceptionForHR(link.SetPath(targetPath));
            if (!string.IsNullOrEmpty(description)) Marshal.ThrowExceptionForHR(link.SetDescription(description));
            if (!string.IsNullOrEmpty(workingDirectory)) Marshal.ThrowExceptionForHR(link.SetWorkingDirectory(workingDirectory));
            if (!string.IsNullOrEmpty(arguments)) Marshal.ThrowExceptionForHR(link.SetArguments(arguments));
            Marshal.ThrowExceptionForHR(file.Save(linkPath, true));
        }
        finally
        {
            if (comObject != null) Marshal.FinalReleaseComObject(comObject);
        }
    }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        [PreserveSig] int GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, nint pfd, uint fFlags);
        [PreserveSig] int GetIDList(out nint ppidl);
        [PreserveSig] int SetIDList(nint pidl);
        [PreserveSig] int GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
        [PreserveSig] int SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        [PreserveSig] int GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
        [PreserveSig] int SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        [PreserveSig] int GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
        [PreserveSig] int SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        [PreserveSig] int GetHotkey(out ushort pwHotkey);
        [PreserveSig] int SetHotkey(ushort wHotkey);
        [PreserveSig] int GetShowCmd(out int piShowCmd);
        [PreserveSig] int SetShowCmd(int iShowCmd);
        [PreserveSig] int GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
        [PreserveSig] int SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        [PreserveSig] int SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        [PreserveSig] int Resolve(nint hwnd, uint fFlags);
        [PreserveSig] int SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport, Guid("0000010b-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPersistFile
    {
        [PreserveSig] int GetClassID(out Guid pClassID);
        [PreserveSig] int IsDirty();
        [PreserveSig] int Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
        [PreserveSig] int Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
        [PreserveSig] int SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
        [PreserveSig] int GetCurFile(out nint ppszFileName);
    }
}
