using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using FolderTrail.Core;

namespace FolderTrail;

internal sealed class FileEntry : INotifyPropertyChanged
{
    private static readonly PropertyChangedEventArgs IconChangedArgs = new(nameof(Icon));
    private ImageSource? _icon;
    private string? _filterInitials;

    internal FileEntry(
        string fullPath,
        string name,
        bool isDirectory,
        ImageSource? icon,
        DateTime modified = default,
        long length = 0,
        string? shortcutTarget = null,
        string? shortcutError = null,
        bool isCloudPlaceholder = false,
        bool needsExactIcon = false,
        bool needsTypeIcon = false)
    {
        FullPath = fullPath;
        Name = name;
        IsDirectory = isDirectory;
        _icon = icon;
        Modified = modified;
        Length = length;
        ShortcutTarget = shortcutTarget;
        ShortcutError = shortcutError;
        IsCloudPlaceholder = isCloudPlaceholder;
        NeedsExactIcon = needsExactIcon;
        NeedsTypeIcon = needsTypeIcon;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string FullPath { get; }
    public string Name { get; }
    internal bool Matches(EntryFilter.Query query) => query.Matches(Name, ref _filterInitials, ChineseInitials.Resolve);
    public bool IsDirectory { get; }
    public ImageSource? Icon
    {
        get => _icon;
        internal set
        {
            if (ReferenceEquals(_icon, value)) return;
            _icon = value;
            PropertyChanged?.Invoke(this, IconChangedArgs);
        }
    }
    public DateTime Modified { get; }
    public long Length { get; }
    public string? ShortcutTarget { get; }
    public string? ShortcutError { get; }
    public bool IsCloudPlaceholder { get; }
    internal bool NeedsExactIcon { get; }
    internal bool NeedsTypeIcon { get; }
    internal bool NeedsIconUpdate => NeedsExactIcon || NeedsTypeIcon;
    public bool IsFolderShortcut => ShortcutTarget != null;
    public bool IsNavigableDirectory => IsDirectory || ShortcutTarget != null;
    public string NavigablePath => ShortcutTarget ?? FullPath;
    public string BadgeGlyph => IsFolderShortcut ? "↗" : IsCloudPlaceholder ? "☁" : "";
    public Visibility BadgeVisibility => IsFolderShortcut || IsCloudPlaceholder ? Visibility.Visible : Visibility.Collapsed;
    public Visibility FolderChevronVisibility => IsNavigableDirectory && !IsFolderShortcut && !IsCloudPlaceholder ? Visibility.Visible : Visibility.Collapsed;
    private string? _extensionBadge;
    public string ExtensionBadge => _extensionBadge ??= ComputeExtensionBadge();
    public Visibility ExtensionBadgeVisibility => ExtensionBadge.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    private string ComputeExtensionBadge()
    {
        if (IsNavigableDirectory || ShortcutError != null || IsCloudPlaceholder) return "";
        int dot = Name.LastIndexOf('.');
        if (dot <= 0 || dot >= Name.Length - 1) return "";
        int len = Name.Length - dot - 1;
        if (len is < 1 or > 5) return "";
        for (int i = dot + 1; i < Name.Length; i++)
        {
            char c = Name[i];
            if (!((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')))
                return "";
        }
        return Name.Substring(dot + 1).ToUpperInvariant();
    }
    public string DisplayToolTip => ShortcutTarget != null
        ? I18n.F("panel.shortcutTooltip", Name, ShortcutTarget)
        : ShortcutError != null
            ? $"{Name}\n{ShortcutError}"
            : IsCloudPlaceholder
                ? I18n.F("panel.cloudTooltip", Name)
                : Name;
}
