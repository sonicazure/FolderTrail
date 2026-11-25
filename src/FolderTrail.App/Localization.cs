using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;

namespace FolderTrail;

internal readonly record struct LanguageOption(string Code, string NativeName);

internal static class I18n
{
    internal const string AutoCode = "Auto";

    internal static readonly LanguageOption[] SupportedLanguages =
    [
        new("zh-CN", "简体中文"),
        new("zh-TW", "繁體中文"),
        new("en", "English"),
        new("ja", "日本語"),
        new("ko", "한국어"),
        new("es", "Español"),
        new("fr", "Français"),
        new("de", "Deutsch"),
        new("pt-BR", "Português (Brasil)"),
        new("ru", "Русский")
    ];

    private static readonly Dictionary<string, Dictionary<string, string>> Catalogs = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object Gate = new();
    private static string _configured = AutoCode;
    private static string _effective = ResolveSystemLanguage();
    private static Dictionary<string, string>? _activeCatalog;
    private static Dictionary<string, string>? _englishCatalog;
    private static Dictionary<string, string>? _chineseCatalog;

    internal static event Action? Changed;

    internal static string ConfiguredLanguage => _configured;
    internal static string EffectiveLanguage => _effective;
    internal static bool IsChinese => _effective.StartsWith("zh", StringComparison.OrdinalIgnoreCase);

    internal static string NormalizeCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Equals(AutoCode, StringComparison.OrdinalIgnoreCase))
            return AutoCode;
        foreach (var item in SupportedLanguages)
        {
            if (item.Code.Equals(code, StringComparison.OrdinalIgnoreCase))
                return item.Code;
        }
        return AutoCode;
    }

    internal static string ResolveSystemLanguage(CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentUICulture;
        string name = culture.Name;
        if (string.IsNullOrEmpty(name)) return "en";

        if (name.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
        {
            if (name.Contains("Hant", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith("-TW", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith("-HK", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith("-MO", StringComparison.OrdinalIgnoreCase))
                return "zh-TW";
            return "zh-CN";
        }

        string twoLetter = culture.TwoLetterISOLanguageName.ToLowerInvariant();
        return twoLetter switch
        {
            "en" => "en",
            "ja" => "ja",
            "ko" => "ko",
            "es" => "es",
            "fr" => "fr",
            "de" => "de",
            "pt" => "pt-BR",
            "ru" => "ru",
            _ => "en"
        };
    }

    internal static void SetLanguage(string? code)
    {
        string normalized = NormalizeCode(code);
        string resolved = normalized == AutoCode ? ResolveSystemLanguage() : normalized;
        bool changed;
        lock (Gate)
        {
            changed = !string.Equals(_configured, normalized, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(_effective, resolved, StringComparison.OrdinalIgnoreCase);
            _configured = normalized;
            _effective = resolved;
            _activeCatalog = LoadCatalog(resolved);
        }
        if (changed) Changed?.Invoke();
    }

    internal static string T(string key)
    {
        lock (Gate)
        {
            _activeCatalog ??= LoadCatalog(_effective);
            if (_activeCatalog.TryGetValue(key, out string? value) && !string.IsNullOrEmpty(value))
                return value;
            _englishCatalog ??= LoadCatalog("en");
            if (_englishCatalog.TryGetValue(key, out value) && !string.IsNullOrEmpty(value))
                return value;
            _chineseCatalog ??= LoadCatalog("zh-CN");
            if (_chineseCatalog.TryGetValue(key, out value) && !string.IsNullOrEmpty(value))
                return value;
        }
        return key;
    }

    internal static string F(string key, params object[] args)
    {
        string template = T(key);
        try
        {
            return string.Format(CultureInfo.CurrentCulture, template, args);
        }
        catch (FormatException)
        {
            return template;
        }
    }

    internal static string[] BuildLanguageChoices()
    {
        var list = new string[SupportedLanguages.Length + 1];
        list[0] = T("settings.language.auto");
        for (int i = 0; i < SupportedLanguages.Length; i++)
            list[i + 1] = SupportedLanguages[i].NativeName;
        return list;
    }

    internal static int LanguageIndex(string? code)
    {
        string normalized = NormalizeCode(code);
        if (normalized == AutoCode) return 0;
        for (int i = 0; i < SupportedLanguages.Length; i++)
        {
            if (SupportedLanguages[i].Code.Equals(normalized, StringComparison.OrdinalIgnoreCase))
                return i + 1;
        }
        return 0;
    }

    internal static string LanguageFromIndex(int index)
    {
        if (index <= 0 || index > SupportedLanguages.Length) return AutoCode;
        return SupportedLanguages[index - 1].Code;
    }

    private static Dictionary<string, string> LoadCatalog(string code)
    {
        if (Catalogs.TryGetValue(code, out var cached)) return cached;

        var assembly = Assembly.GetExecutingAssembly();
        string suffix = ".Locales." + code + ".json";
        string? resourceName = assembly.GetManifestResourceNames()
            .FirstOrDefault(name => name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));

        Dictionary<string, string> table = new(StringComparer.Ordinal);
        if (resourceName != null)
        {
            using var stream = assembly.GetManifestResourceStream(resourceName);
            if (stream != null)
            {
                using var reader = new StreamReader(stream);
                var parsed = JsonSerializer.Deserialize<Dictionary<string, string>>(reader.ReadToEnd());
                if (parsed != null)
                    table = new Dictionary<string, string>(parsed, StringComparer.Ordinal);
            }
        }

        Catalogs[code] = table;
        return table;
    }
}
