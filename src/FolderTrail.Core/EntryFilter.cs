using System;
using System.Text;

namespace FolderTrail.Core;

public static class EntryFilter
{
    public static bool Matches(string name, string query, Func<char, char?>? initialResolver = null)
    {
        string? initials = null;
        return new Query(query).Matches(name, ref initials, initialResolver);
    }

    public sealed class Query
    {
        private readonly string _text;
        private readonly (string Text, string Initials)[] _tokens;

        public Query(string? text)
        {
            _text = text?.Trim() ?? "";
            string[] words = _text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            _tokens = Array.ConvertAll(words, word => (word, NormalizeToken(word)));
        }

        // Keep the initials cache with the name for repeated queries against the same directory entry.
        public bool Matches(string name, ref string? initials, Func<char, char?>? initialResolver = null)
        {
            if (_text.Length == 0) return true;
            if (string.IsNullOrEmpty(name)) return false;
            if (name.Contains(_text, StringComparison.OrdinalIgnoreCase)) return true;

            foreach (var token in _tokens)
            {
                if (name.Contains(token.Text, StringComparison.OrdinalIgnoreCase)) continue;
                if (token.Initials.Length == 0) return false;
                initials ??= BuildInitials(name, initialResolver);
                if (!initials.Contains(token.Initials, StringComparison.OrdinalIgnoreCase)) return false;
            }
            return true;
        }
    }

    public static string BuildInitials(string text, Func<char, char?>? initialResolver = null)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var builder = new StringBuilder(text.Length);
        foreach (char ch in text)
        {
            if (char.IsAsciiLetterOrDigit(ch))
                builder.Append(char.ToLowerInvariant(ch));
            else if (initialResolver != null && initialResolver(ch) is { } initial)
                builder.Append(char.ToLowerInvariant(initial));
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
