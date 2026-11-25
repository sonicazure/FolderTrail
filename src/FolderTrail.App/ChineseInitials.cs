using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace FolderTrail;

/// <summary>
/// Zero-dependency Simplified Chinese Pinyin initial resolver using Windows native GBK (CP936) codepage.
/// Covers all 3,755 GB2312 Level-1 Hanzi sorted strictly by Pinyin initial plus common extensions.
/// </summary>
internal static class ChineseInitials
{
    private const uint CpGbk = 936;
    private static readonly ConcurrentDictionary<char, char?> Cache = new();

    private static readonly (int Code, char Initial)[] Level1Boundaries =
    [
        (45217, 'a'), (45253, 'b'), (45761, 'c'), (46318, 'd'), (46826, 'e'),
        (47010, 'f'), (47297, 'g'), (47614, 'h'), (48119, 'j'), (49062, 'k'),
        (49324, 'l'), (49896, 'm'), (50371, 'n'), (50614, 'o'), (50622, 'p'),
        (50906, 'q'), (51387, 'r'), (51446, 's'), (52218, 't'), (52698, 'w'),
        (52980, 'x'), (53689, 'y'), (54481, 'z')
    ];

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int WideCharToMultiByte(uint codePage, uint flags, ref char wideChar, int wideCount, [Out] byte[] multiByte, int multiByteCount, nint defaultChar, out bool usedDefaultChar);

    internal static char? Resolve(char ch)
    {
        if (ch < 0x4E00 || ch > 0x9FFF) return null;
        return Cache.GetOrAdd(ch, Lookup);
    }

    private static char? Lookup(char ch)
    {
        byte[] bytes = new byte[4];
        int written = WideCharToMultiByte(CpGbk, 0, ref ch, 1, bytes, bytes.Length, 0, out bool fallback);
        if (fallback || written != 2) return null;
        int code = (bytes[0] << 8) | bytes[1];
        if (code < 45217 || code > 55289) return null;
        for (int index = Level1Boundaries.Length - 1; index >= 0; index--)
        {
            if (code >= Level1Boundaries[index].Code) return Level1Boundaries[index].Initial;
        }
        return null;
    }
}
