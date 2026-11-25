using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using System.Xml.Linq;
using Microsoft.Win32;

namespace FolderTrail;

internal sealed record ExtractedDocument(string KindLabel, string Text, bool Truncated);

internal static class PreviewHandlers
{
    private const string PreviewHandlerKey = @"ShellEx\{8895b1c6-b41f-4c1c-a562-0d564250836f}";
    private const long MaxOpenXmlBytes = 16L * 1024 * 1024;
    private const int MaxExtractedChars = 32_000;

    internal static readonly HashSet<string> DocumentExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf", ".docx", ".doc", ".pptx", ".ppt", ".xlsx", ".xls", ".rtf", ".odt", ".ods", ".odp"
    };

    internal static readonly HashSet<string> OpenXmlExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".docx", ".pptx", ".xlsx"
    };

    internal static Guid? ResolveHandlerClsid(string extension)
    {
        if (string.IsNullOrWhiteSpace(extension)) return null;
        string ext = extension.StartsWith('.') ? extension : "." + extension;

        if (TryReadClsid($@"{ext}\{PreviewHandlerKey}", out var direct)) return direct;

        try
        {
            using var extKey = Registry.ClassesRoot.OpenSubKey(ext);
            if (extKey?.GetValue(null) is string progId && !string.IsNullOrWhiteSpace(progId))
            {
                if (TryReadClsid($@"{progId}\{PreviewHandlerKey}", out var fromProgId)) return fromProgId;
            }
        }
        catch { }

        if (TryReadClsid($@"SystemFileAssociations\{ext}\{PreviewHandlerKey}", out var fromAssoc)) return fromAssoc;
        return null;
    }

    private static bool TryReadClsid(string subKey, out Guid clsid)
    {
        clsid = Guid.Empty;
        try
        {
            using var key = Registry.ClassesRoot.OpenSubKey(subKey);
            if (key?.GetValue(null) is string raw && Guid.TryParse(raw.Trim(), out clsid) && clsid != Guid.Empty)
                return true;
        }
        catch { }
        return false;
    }

    internal static ExtractedDocument? TryExtractOpenXmlText(string path, CancellationToken token)
    {
        string ext = Path.GetExtension(path);
        if (!OpenXmlExtensions.Contains(ext)) return null;

        try
        {
            token.ThrowIfCancellationRequested();
            byte[] bytes;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                if (fs.Length <= 0 || fs.Length > MaxOpenXmlBytes) return null;
                bytes = new byte[fs.Length];
                int readTotal = 0;
                while (readTotal < bytes.Length)
                {
                    token.ThrowIfCancellationRequested();
                    int n = fs.Read(bytes, readTotal, bytes.Length - readTotal);
                    if (n == 0) break;
                    readTotal += n;
                }
            }

            using var ms = new MemoryStream(bytes, writable: false);
            using var zip = new ZipArchive(ms, ZipArchiveMode.Read, leaveOpen: false);

            return ext.ToLowerInvariant() switch
            {
                ".docx" => ExtractDocx(zip, token),
                ".pptx" => ExtractPptx(zip, token),
                ".xlsx" => ExtractXlsx(zip, token),
                _ => null
            };
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
    }

    private static ExtractedDocument? ExtractDocx(ZipArchive zip, CancellationToken token)
    {
        var entry = zip.GetEntry("word/document.xml");
        if (entry == null) return null;
        using var stream = entry.Open();
        var doc = XDocument.Load(stream);
        XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

        var sb = new StringBuilder();
        bool truncated = false;
        foreach (var p in doc.Descendants(w + "p"))
        {
            token.ThrowIfCancellationRequested();
            var line = new StringBuilder();
            foreach (var node in p.Descendants())
            {
                if (node.Name == w + "t") line.Append(node.Value);
                else if (node.Name == w + "tab") line.Append('\t');
                else if (node.Name == w + "br") line.AppendLine();
            }
            string text = line.ToString().TrimEnd();
            if (text.Length == 0) continue;
            if (sb.Length + text.Length > MaxExtractedChars)
            {
                sb.Append(text.AsSpan(0, Math.Max(0, MaxExtractedChars - sb.Length)));
                truncated = true;
                break;
            }
            if (sb.Length > 0) sb.AppendLine().AppendLine();
            sb.Append(text);
        }

        string result = sb.Length == 0 ? I18n.T("preview.docx.empty") : sb.ToString();
        return new ExtractedDocument(I18n.T("preview.docx.kind"), result, truncated);
    }

    private static ExtractedDocument? ExtractPptx(ZipArchive zip, CancellationToken token)
    {
        var slideEntries = zip.Entries
            .Where(e => e.FullName.StartsWith("ppt/slides/slide", StringComparison.OrdinalIgnoreCase)
                && e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
            .Select(e => (Entry: e, Index: ParseSlideNumber(e.FullName)))
            .Where(x => x.Index > 0)
            .OrderBy(x => x.Index)
            .ToArray();
        if (slideEntries.Length == 0) return null;

        XNamespace a = "http://schemas.openxmlformats.org/drawingml/2006/main";
        var sb = new StringBuilder();
        bool truncated = false;

        foreach (var (entry, index) in slideEntries)
        {
            token.ThrowIfCancellationRequested();
            using var stream = entry.Open();
            var doc = XDocument.Load(stream);
            var lines = doc.Descendants(a + "p")
                .Select(p => string.Concat(p.Descendants(a + "t").Select(t => t.Value)).Trim())
                .Where(s => s.Length > 0)
                .ToArray();
            if (lines.Length == 0) continue;

            string block = I18n.F("preview.pptx.slideHeader", index) + string.Join("\r\n", lines);
            if (sb.Length + block.Length > MaxExtractedChars)
            {
                sb.Append(block.AsSpan(0, Math.Max(0, MaxExtractedChars - sb.Length)));
                truncated = true;
                break;
            }
            if (sb.Length > 0) sb.AppendLine().AppendLine();
            sb.Append(block);
        }

        string result = sb.Length == 0 ? I18n.F("preview.pptx.empty", slideEntries.Length) : sb.ToString();
        return new ExtractedDocument(I18n.F("preview.pptx.kind", slideEntries.Length), result, truncated);
    }

    private static int ParseSlideNumber(string fullName)
    {
        var match = Regex.Match(fullName, @"slide(\d+)\.xml$", RegexOptions.IgnoreCase);
        return match.Success && int.TryParse(match.Groups[1].Value, out int n) ? n : -1;
    }

    private static ExtractedDocument? ExtractXlsx(ZipArchive zip, CancellationToken token)
    {
        var sharedStrings = new List<string>();
        var sharedEntry = zip.GetEntry("xl/sharedStrings.xml");
        if (sharedEntry != null)
        {
            using var sStream = sharedEntry.Open();
            var sDoc = XDocument.Load(sStream);
            XNamespace ns = sDoc.Root?.Name.Namespace ?? XNamespace.None;
            foreach (var si in sDoc.Descendants(ns + "si"))
            {
                token.ThrowIfCancellationRequested();
                sharedStrings.Add(string.Concat(si.Descendants(ns + "t").Select(t => t.Value)));
            }
        }

        var sheetEntry = zip.GetEntry("xl/worksheets/sheet1.xml")
            ?? zip.Entries.FirstOrDefault(e => e.FullName.StartsWith("xl/worksheets/sheet", StringComparison.OrdinalIgnoreCase)
                && e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase));
        if (sheetEntry == null) return null;

        using var sheetStream = sheetEntry.Open();
        var sheetDoc = XDocument.Load(sheetStream);
        XNamespace sNs = sheetDoc.Root?.Name.Namespace ?? XNamespace.None;

        var sb = new StringBuilder();
        bool truncated = false;
        int rowCount = 0;
        const int maxRows = 120;

        foreach (var row in sheetDoc.Descendants(sNs + "row"))
        {
            token.ThrowIfCancellationRequested();
            if (++rowCount > maxRows) { truncated = true; break; }

            var cells = new List<string>();
            foreach (var cell in row.Elements(sNs + "c"))
            {
                string? type = cell.Attribute("t")?.Value;
                string value = "";
                if (type == "inlineStr")
                {
                    value = string.Concat(cell.Descendants(sNs + "t").Select(t => t.Value));
                }
                else
                {
                    string raw = cell.Element(sNs + "v")?.Value ?? "";
                    if (type == "s" && int.TryParse(raw, out int idx) && idx >= 0 && idx < sharedStrings.Count)
                        value = sharedStrings[idx];
                    else
                        value = raw;
                }
                cells.Add(value.Replace('\r', ' ').Replace('\n', ' ').Trim());
            }

            while (cells.Count > 0 && cells[^1].Length == 0) cells.RemoveAt(cells.Count - 1);
            if (cells.Count == 0) continue;

            string line = string.Join("  |  ", cells);
            if (sb.Length + line.Length > MaxExtractedChars)
            {
                sb.Append(line.AsSpan(0, Math.Max(0, MaxExtractedChars - sb.Length)));
                truncated = true;
                break;
            }
            if (sb.Length > 0) sb.AppendLine();
            sb.Append(line);
        }

        string result = sb.Length == 0 ? I18n.T("preview.xlsx.empty") : sb.ToString();
        return new ExtractedDocument(I18n.T("preview.xlsx.kind"), result, truncated);
    }
}

internal sealed class PreviewHandlerHost : HwndHost
{
    private const int WsChild = 0x40000000;
    private const int WsVisible = 0x10000000;
    private const int WsClipSiblings = 0x04000000;
    private const int WsClipChildren = 0x02000000;
    private const int WmEraseBkgnd = 0x0014;
    private const int SwHide = 0;
    private const int SwShowNoActivate = 4;
    private const uint StgmRead = 0x00000000;
    private const uint StgmShareDenyNone = 0x00000040;
    private const long MaxMemoryStreamBytes = 24L * 1024 * 1024;
    private static readonly Guid ShellItemIid = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");

    private readonly Guid _clsid;
    private readonly string _filePath;
    private readonly DispatcherTimer _resizeSettleTimer;
    private nint _hostHwnd;
    private IPreviewHandler? _handler;
    private IStream? _comStream;
    private bool _loaded;
    private bool _inSizeMove;
    private bool _hiddenDuringResize;
    private bool _hasPendingResize;
    private bool _syncImmediatelyNextPos;
    private int _lastRectWidth;
    private int _lastRectHeight;
    private int _pendingWidth;
    private int _pendingHeight;

    internal bool LoadedSuccessfully => _loaded;
    internal event Action<bool>? ResizingOverlayChanged;

    internal PreviewHandlerHost(Guid clsid, string filePath)
    {
        _clsid = clsid;
        _filePath = filePath;
        _resizeSettleTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(75) };
        _resizeSettleTimer.Tick += OnResizeSettleTick;
    }

    internal void BeginInteractiveSizeMove()
    {
        if (!_loaded || _hostHwnd == 0) return;
        _inSizeMove = true;
    }

    internal void OnInteractiveSizing()
    {
        if (!_loaded || _hostHwnd == 0) return;
        _inSizeMove = true;
        SuspendNativeSurfaceForResize();
    }

    internal void EndInteractiveSizeMove()
    {
        _inSizeMove = false;
        _resizeSettleTimer.Stop();
        CommitPendingResize(restoreVisibility: true);
    }

    private void SuspendNativeSurfaceForResize()
    {
        // Crucial: set BOTH WPF Visibility.Hidden and Win32 SW_HIDE. Calling only Win32 SW_HIDE causes WPF's
        // HwndHost.UpdateWindowPos to force SW_SHOWNA back on every layout pass, producing 60Hz show/hide flicker!
        if (!_hiddenDuringResize)
        {
            _hiddenDuringResize = true;
            Visibility = Visibility.Hidden;
            if (_hostHwnd != 0) ShowWindow(_hostHwnd, SwHide);
            ResizingOverlayChanged?.Invoke(true);
        }
        _resizeSettleTimer.Stop();
        _resizeSettleTimer.Interval = TimeSpan.FromMilliseconds(450);
        _resizeSettleTimer.Start();
    }

    protected override HandleRef BuildWindowCore(HandleRef hwndParent)
    {
        double scale = Native.ScaleForWindow(hwndParent.Handle);
        int width = Math.Max(1, (int)Math.Ceiling(ActualWidth * scale));
        int height = Math.Max(1, (int)Math.Ceiling(ActualHeight * scale));
        _hostHwnd = CreateWindowEx(0, "static", "", WsChild | WsVisible | WsClipChildren | WsClipSiblings, 0, 0, width, height, hwndParent.Handle, 0, 0, 0);
        if (_hostHwnd != 0)
        {
            _lastRectWidth = width;
            _lastRectHeight = height;
            _loaded = TryAttachHandler(_hostHwnd, width, height);
        }
        return new HandleRef(this, _hostHwnd);
    }

    protected override nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        // Suppress GDI background erase on the Win32 static host so resizing never flashes blank gray/white over prevhost.exe.
        if (msg == WmEraseBkgnd)
        {
            handled = true;
            return new nint(1);
        }
        return base.WndProc(hwnd, msg, wParam, lParam, ref handled);
    }

    protected override void OnWindowPositionChanged(Rect rcBoundingBox)
    {
        int width = Math.Max(1, (int)Math.Ceiling(rcBoundingBox.Width));
        int height = Math.Max(1, (int)Math.Ceiling(rcBoundingBox.Height));

        if (_hiddenDuringResize)
        {
            // While resizing, keep the out-of-proc D3D/WebView2/Office child completely suspended & hidden.
            _pendingWidth = width;
            _pendingHeight = height;
            _hasPendingResize = true;
            _resizeSettleTimer.Stop();
            _resizeSettleTimer.Interval = TimeSpan.FromMilliseconds(450);
            _resizeSettleTimer.Start();
            return;
        }

        base.OnWindowPositionChanged(rcBoundingBox);
        if (_handler == null || !_loaded || _hostHwnd == 0) return;

        // Pure window move (no size change): skip out-of-proc COM SetRect completely.
        if (width == _lastRectWidth && height == _lastRectHeight && !_hasPendingResize)
            return;

        _pendingWidth = width;
        _pendingHeight = height;
        _hasPendingResize = true;

        if (_inSizeMove)
        {
            SuspendNativeSurfaceForResize();
            return;
        }

        if (_syncImmediatelyNextPos)
        {
            _syncImmediatelyNextPos = false;
            _resizeSettleTimer.Stop();
            CommitPendingResize(restoreVisibility: false);
            return;
        }

        // Non-modal programmatic/snap resize: coalesce bursts via a short debounce timer.
        _resizeSettleTimer.Stop();
        _resizeSettleTimer.Interval = TimeSpan.FromMilliseconds(75);
        _resizeSettleTimer.Start();
    }

    private void OnResizeSettleTick(object? sender, EventArgs args)
    {
        if (_inSizeMove)
        {
            // Failsafe: if WM_EXITSIZEMOVE was ever missed after mouse release, recover cleanly.
            if (!Native.PrimaryButtonDown) EndInteractiveSizeMove();
            return;
        }
        _resizeSettleTimer.Stop();
        CommitPendingResize(restoreVisibility: true);
    }

    private void CommitPendingResize(bool restoreVisibility)
    {
        if (_handler == null || !_loaded || _hostHwnd == 0)
        {
            _hasPendingResize = false;
            if (_hiddenDuringResize)
            {
                _hiddenDuringResize = false;
                Visibility = Visibility.Visible;
                ResizingOverlayChanged?.Invoke(false);
            }
            return;
        }
        bool wasHidden = _hiddenDuringResize;
        if (wasHidden)
        {
            // WPF pauses OnWindowPositionChanged while Visibility=Hidden, so compute the exact current physical size directly.
            double scale = Native.ScaleForWindow(_hostHwnd);
            int curW = Math.Max(1, (int)Math.Ceiling(ActualWidth * scale));
            int curH = Math.Max(1, (int)Math.Ceiling(ActualHeight * scale));
            _pendingWidth = curW;
            _pendingHeight = curH;
            _hasPendingResize = true;
        }
        if (_hasPendingResize)
        {
            _hasPendingResize = false;
            int w = Math.Max(1, _pendingWidth);
            int h = Math.Max(1, _pendingHeight);
            if (w != _lastRectWidth || h != _lastRectHeight)
            {
                _lastRectWidth = w;
                _lastRectHeight = h;
                try
                {
                    var rect = new NativeRect(0, 0, w, h);
                    _handler.SetRect(ref rect);
                }
                catch { }
            }
        }
        if (restoreVisibility && wasHidden)
        {
            _hiddenDuringResize = false;
            _syncImmediatelyNextPos = true;
            Visibility = Visibility.Visible;
            ShowWindow(_hostHwnd, SwShowNoActivate);
            InvalidateRect(_hostHwnd, 0, false);
            ResizingOverlayChanged?.Invoke(false);
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(SyncFinalRectAfterRestore));
        }
    }

    private void SyncFinalRectAfterRestore()
    {
        _syncImmediatelyNextPos = false;
        if (_handler == null || !_loaded || _hostHwnd == 0 || _hiddenDuringResize || _inSizeMove) return;
        double scale = Native.ScaleForWindow(_hostHwnd);
        int w = Math.Max(1, (int)Math.Ceiling(ActualWidth * scale));
        int h = Math.Max(1, (int)Math.Ceiling(ActualHeight * scale));
        if (w == _lastRectWidth && h == _lastRectHeight) return;
        _lastRectWidth = w;
        _lastRectHeight = h;
        try
        {
            var rect = new NativeRect(0, 0, w, h);
            _handler.SetRect(ref rect);
            InvalidateRect(_hostHwnd, 0, false);
        }
        catch { }
    }

    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        _resizeSettleTimer.Stop();
        UnloadHandler();
        if (hwnd.Handle != 0) DestroyWindow(hwnd.Handle);
        _hostHwnd = 0;
    }

    internal void UnloadHandler()
    {
        _resizeSettleTimer.Stop();
        _inSizeMove = false;
        _hiddenDuringResize = false;
        _hasPendingResize = false;
        var handler = _handler;
        _handler = null;
        _loaded = false;
        if (handler != null)
        {
            try { handler.Unload(); } catch { }
            try { Marshal.FinalReleaseComObject(handler); } catch { }
        }
        var stream = _comStream;
        _comStream = null;
        if (stream != null)
        {
            try { Marshal.FinalReleaseComObject(stream); } catch { }
        }
    }

    private bool TryAttachHandler(nint hwnd, int width, int height)
    {
        object? instance = null;
        try
        {
            var comType = Type.GetTypeFromCLSID(_clsid, throwOnError: false);
            if (comType == null) return false;
            instance = Activator.CreateInstance(comType);
            if (instance is not IPreviewHandler handler) return false;

            if (!InitializeHandler(instance))
            {
                try { Marshal.FinalReleaseComObject(instance); } catch { }
                return false;
            }

            _handler = handler;
            var rect = new NativeRect(0, 0, Math.Max(1, width), Math.Max(1, height));
            int hrWin = handler.SetWindow(hwnd, ref rect);
            if (hrWin != 0) { UnloadHandler(); return false; }
            handler.SetRect(ref rect);
            int hrPreview = handler.DoPreview();
            if (hrPreview != 0) { UnloadHandler(); return false; }
            return true;
        }
        catch (Exception error)
        {
            Paths.Log("PreviewHandler attach: " + error.Message);
            if (_handler != null) UnloadHandler();
            else if (instance != null)
            {
                try { Marshal.FinalReleaseComObject(instance); } catch { }
            }
            return false;
        }
    }

    private bool InitializeHandler(object instance)
    {
        // Prefer IInitializeWithStream using an in-memory copy so we never lock open Word/Excel/PDF files.
        if (instance is IInitializeWithStream withStream)
        {
            var stream = TryCreateReadStream(_filePath);
            if (stream != null)
            {
                _comStream = stream;
                if (withStream.Initialize(stream, StgmRead) == 0) return true;
                try { Marshal.FinalReleaseComObject(stream); } catch { }
                _comStream = null;
            }
        }

        if (instance is IInitializeWithFile withFile)
        {
            if (withFile.Initialize(_filePath, StgmRead) == 0) return true;
        }

        if (instance is IInitializeWithItem withItem)
        {
            var iid = ShellItemIid;
            if (SHCreateItemFromParsingName(_filePath, 0, ref iid, out nint shellItem) == 0 && shellItem != 0)
            {
                try
                {
                    if (withItem.Initialize(shellItem, StgmRead) == 0) return true;
                }
                finally { Marshal.Release(shellItem); }
            }
        }

        return false;
    }

    private static IStream? TryCreateReadStream(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length <= 0) return null;
            if (info.Length <= MaxMemoryStreamBytes)
            {
                byte[] bytes;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    bytes = new byte[fs.Length];
                    int offset = 0;
                    while (offset < bytes.Length)
                    {
                        int read = fs.Read(bytes, offset, bytes.Length - offset);
                        if (read == 0) break;
                        offset += read;
                    }
                }
                nint hGlobal = Marshal.AllocHGlobal(bytes.Length);
                try
                {
                    Marshal.Copy(bytes, 0, hGlobal, bytes.Length);
                    if (CreateStreamOnHGlobal(hGlobal, true, out var memStream) == 0 && memStream != null)
                        return memStream;
                    Marshal.FreeHGlobal(hGlobal);
                }
                catch
                {
                    Marshal.FreeHGlobal(hGlobal);
                    throw;
                }
            }
            if (SHCreateStreamOnFileEx(path, StgmRead | StgmShareDenyNone, 0, false, 0, out var fileStream) == 0)
                return fileStream;
        }
        catch { }
        return null;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowEx(int exStyle, string className, string windowName, int style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(nint hwnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint hwnd, int cmdShow);

    [DllImport("user32.dll")]
    private static extern bool InvalidateRect(nint hwnd, nint rect, bool erase);

    [DllImport("ole32.dll")]
    private static extern int CreateStreamOnHGlobal(nint hGlobal, bool deleteOnRelease, out IStream? stream);

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateStreamOnFileEx(string file, uint grfMode, uint attributes, bool create, nint template, out IStream? stream);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string path, nint context, ref Guid iid, out nint item);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect(int left, int top, int right, int bottom)
    {
        public int Left = left, Top = top, Right = right, Bottom = bottom;
    }

    [ComImport, Guid("8895b1c6-b41f-4c1c-a562-0d564250836f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPreviewHandler
    {
        [PreserveSig] int SetWindow(nint hwnd, ref NativeRect rect);
        [PreserveSig] int SetRect(ref NativeRect rect);
        [PreserveSig] int DoPreview();
        [PreserveSig] int Unload();
        [PreserveSig] int SetFocus();
        [PreserveSig] int QueryFocus(out nint phwnd);
        [PreserveSig] int TranslateAccelerator(nint pmsg);
    }

    [ComImport, Guid("b7d14566-0509-4cce-a71f-0a554233bd9b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IInitializeWithFile
    {
        [PreserveSig] int Initialize([MarshalAs(UnmanagedType.LPWStr)] string pszFilePath, uint grfMode);
    }

    [ComImport, Guid("b824b49d-22ac-4161-ac8a-9916e8fa3f7f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IInitializeWithStream
    {
        [PreserveSig] int Initialize(IStream pstream, uint grfMode);
    }

    [ComImport, Guid("7f73be3f-fb79-493c-a6c7-7ee14e245841"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IInitializeWithItem
    {
        [PreserveSig] int Initialize(nint psi, uint grfMode);
    }
}
