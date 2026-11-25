using System;
using System.Text;

namespace FolderTrail.Core;

/// <summary>
/// Fast, high-precision matcher for type-to-filter in a single directory panel.
/// Supports case-insensitive substring, contiguous Pinyin initials (+ alphanumeric),
/// and space-separated multi-token AND queries without noisy far-apart subsequence hits.
/// </summary>
public static class EntryFilter
{
    public static bool Matches(string name, string query, Func<char, char?>? initialResolver = null)
    {
        if (string.IsNullOrWhiteSpace(query)) return true;
        if (string.IsNullOrEmpty(name)) return false;

        string trimmed = query.Trim();
        if (trimmed.Length == 0) return true;

        // 1. Direct full-query substring match.
        if (name.Contains(trimmed, StringComparison.OrdinalIgnoreCase)) return true;

        string initials = BuildInitials(name, initialResolver);

        // 2. Space-separated multi-token AND match (each token matches either raw name or contiguous initials).
        string[] tokens = trimmed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        foreach (string token in tokens)
        {
            if (name.Contains(token, StringComparison.OrdinalIgnoreCase)) continue;
            string normalizedToken = NormalizeToken(token);
            if (normalizedToken.Length == 0 || !initials.Contains(normalizedToken, StringComparison.OrdinalIgnoreCase))
                return false;
        }
        return true;
    }

    public static string BuildInitials(string text, Func<char, char?>? initialResolver = null)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var builder = new StringBuilder(text.Length);
        foreach (char ch in text)
        {
            if (char.IsAsciiLetterOrDigit(ch))
            {
                builder.Append(char.ToLowerInvariant(ch));
            }
            else if (initialResolver != null && initialResolver(ch) is { } initial)
            {
                builder.Append(char.ToLowerInvariant(initial));
            }
        }
        return builder.ToString();
    }

    private static string NormalizeToken(string token)
    {
        var builder = new StringBuilder(token.Length);
        foreach (char ch in token)
        {
            if (char.IsAsciiLetterOrDigit(ch)) builder.Append(char.ToLowerInvariant(ch));
        }
        return builder.ToString();
    }
}
