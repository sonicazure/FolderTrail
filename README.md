# FolderTrail · 径览

[English](README.md) | [简体中文](README.zh-CN.md)

**Stop opening five File Explorer windows just to grab one file from your desktop.**  
**Right-drag any desktop folder, cascade through levels like a fan, preview PDFs/Office docs on the spot, and let go.**

---

## Picture This Everyday Windows Moment

You are deep inside a document, a slide deck, or a code editor. All you need is **one PDF, one reference screenshot, or one client spreadsheet** buried four folders deep on your desktop.

The traditional Windows ritual:
> Minimize what you are doing → double-click Folder A → double-click Folder B → double-click Folder C → open three look-alike files until you find the right one → close four File Explorer windows blocking your screen → try to remember what you were writing.

**Now try it with FolderTrail:**

### 1. One Flick, Four Levels Deep — Zero Explorer Clutter
Hold **Right-Click** (or Middle-Click) on any desktop folder and flick in **any direction**—up, down, left, or right. A crisp, weightless panel glides out where your cursor already is. Hover over subfolders to cascade outward; if screen edge is tight, drag a panel's title bar or right-drag a subfolder to bend the trail in another direction. Grab your file, and the entire trail vanishes cleanly behind you.

### 2. Instant Native Preview + Multi-Window Reference Pinning
Not sure whether `Proposal_v3_final.pdf` or `Proposal_v4_rev2.pdf` has the chart you need? Hover over it and tap **`Space`** (or Middle-Click). Images, source code, plain text, **native Windows PDF / Word / PowerPoint / Excel previews**, and shell thumbnails appear instantly—without launching heavy apps.  
Need to read two PDFs and a screenshot while writing? Click the **Pin** icon on any preview to detach it as a **standalone, resizable, draggable floating window** (ordinary desktop level or Always on Top). Keep up to 10 reference windows open side-by-side—no more Alt+Tab tennis.

### 3. Hands-On-Keyboard Instant Filtering
A folder with 200 files? Don't scroll. Just **start typing** while a panel is open—FolderTrail filters live by filename (plus Chinese Pinyin initials for CJK filenames). Hit **`Enter`** to open, **`Backspace`** to peel back one level, or **`Alt + Space`** (Global Recall) to stash your entire open trail out of the way and summon it back in place whenever you need it.

### 4. Tidy Up on the Fly — With Fearless `Ctrl + Z`
Drag files directly into subfolders, or drop them between items to **save your own persistent manual order** without messing up Windows Explorer's view. Rename inline with **`F2`**, create folders, copy/cut/paste, or recycle using **Windows' native conflict & progress dialogs**—and hit **`Ctrl + Z`** to undo both file operations and manual reordering together.

> **100% Portable · Zero Registry Writes · Zero Third-Party NuGet Dependencies**  
> Built cleanly with pure C# / WPF (.NET 10) and native Win32/Shell interop. Drop it in a folder, run it, delete the folder whenever you want—it leaves nothing behind.

---

## 30-Second Quick Start

1. **Launch `FolderTrail.exe`** — Choose your preferred view (List or 4-column Icon Grid), theme, and language in Settings. Close the Settings window and FolderTrail stays quietly in the system tray.
2. **Pull out a desktop folder** — Hold **Right-Click** on any local folder (or folder shortcut) on your desktop, slide slightly in any direction, and release.
3. **Glide through the trail**:
   - **Hover** a subfolder to cascade to the next level (hover-corridor protection prevents accidental closes when moving diagonally).
   - **Right-drag** a subfolder inside a panel, or **Left-drag a panel's title bar**, to choose/change its expand direction.
   - **Hover + `Space`** (or Middle-Click) to Quick Preview; click the **Pin** button to keep previews floating on your desktop.
   - **Just type** to filter; **`F2`** to inline rename; **`Backspace`** to collapse the deepest level; **`Esc`** to cancel/dismiss.

### Essential Shortcuts

| Action | Shortcut / Gesture |
| --- | --- |
| Expand desktop folder | Right-drag (or Middle-drag / Both — configurable) |
| Choose subfolder direction | Right-drag subfolder / Left-drag title bar / `Hover + Alt + Arrow` |
| Quick Preview | `Hover + Space` or Middle-Click |
| Pin panel (Desktop → Topmost → Unpin) | `Ctrl + P` or click Pin icon (Right-click Pin to unpin) |
| Instant filter | Just start typing (`Esc` to clear) |
| Global Recall (stash / restore trail) | `Alt + Space` (enable in Settings) |
| Collapse deepest level | `Backspace` |
| Open file / enter folder | `Enter` or `→` |
| Inline rename | `F2` |
| Recycle / Undo | `Delete` / `Ctrl + Z` |
| Cancel gesture / close preview / dismiss | `Esc` |

---

## Why FolderTrail

- **Four Fluid Gesture Skins & Three Color Tones**: Choose between *Orbital Arc*, *Glass Dew*, *Hollow Halo*, and *Tidal Bow* paired with *Aqua*, *Amber*, and *Mist* palettes—adapting seamlessly to Windows Light & Dark mode.
- **High-Refresh Smoothness**: Monitor-refresh-aware animations (60–144 Hz), background directory prefetching, virtualized list & 4-column grid panels, and flicker-free native PDF/Office preview resizing.
- **Thoughtful Cloud & Link Safety**: Hydrated cloud-sync folders (e.g., synced OneDrive) work smoothly; unhydrated cloud placeholders are clearly badged and never forcibly downloaded by previews.
- **Clean Launch at Sign-In**: Optional silent startup uses a plain `.lnk` shortcut in your user `Startup` folder only—zero registry keys, removed immediately when toggled off.

---

## 10 Built-In Languages

FolderTrail ships with **10 interface languages** inside the single executable (zero external locale folders to manage). By default it follows your Windows UI language automatically, and you can hot-switch instantly under **Settings → General → Language**:

`简体中文` · `繁體中文` · `English` · `日本語` · `한국어` · `Español` · `Français` · `Deutsch` · `Português (Brasil)` · `Русский`

---

## Download & Quick Start

Head to the **[Releases](../../releases)** page and pick the package that fits you:

| Package | Size | Requirements | Best For |
| --- | --- | --- | --- |
| `FolderTrail-*-win-x64-standalone.zip` | ~59 MB | Windows 10 / 11 (x64) | **Zero setup** — single self-contained `.exe`, includes .NET 10 runtime |
| `FolderTrail-*-win-x64-framework-dependent.zip` | **< 1 MB** | Windows 10 / 11 (x64) + [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) | Minimal download footprint |

All release archives include `SHA256SUMS.txt` generated directly by GitHub Actions.

### SmartScreen & Antivirus Note
- Because FolderTrail is an independent open-source project without an expensive commercial code-signing certificate, Windows SmartScreen may show an *"Unknown publisher"* prompt on first run (click **More info → Run anyway**).
- FolderTrail installs standard Windows low-level mouse/keyboard hooks (`WH_MOUSE_LL` / `WH_KEYBOARD_LL`) solely to detect desktop folder drag gestures and shortcuts locally. All source code is open and verifiable, and official binaries are built transparently via GitHub Actions.

### Scope & Current Boundaries
- **OS**: Windows 10 / Windows 11 (64-bit).
- **Supported targets**: Local desktop folders, folder shortcuts (`.lnk`), and locally synced cloud folders.
- **Out of scope by design**: Network shares (UNC), directory junctions/symlinks, unhydrated cloud-only directories, and drag triggers inside Windows File Explorer windows (Explorer keeps its own native mouse behavior).

---

## Build from Source

Requirements: **Windows 10/11** and **.NET 10 SDK**.

```powershell
# Run core unit checks and build Release
.\build.ps1

# Publish standalone single-file app to ./app/FolderTrail.exe
.\build.ps1 -Publish

# Or publish lightweight (< 1 MB) framework-dependent single-file app
.\build.ps1 -Publish -FrameworkDependent

# Run full automated WPF window interaction checks & Shell file-operation checks
.\check-source.ps1 -Mode Window
.\check-source.ps1 -Mode Shell

# Verify browsing separately, and compare directory, filter, and manual-order workloads
.\check-source.ps1 -Mode Browse
.\check-source.ps1 -Mode Folder

# Build and verify an isolated portable zip archive
.\package.ps1 -Verify
```

---

## Acknowledgements & License

Interaction inspiration was drawn from [Folder Peek](https://github.com/7nicetoseeu/Folder-Peek) and [Hover Folder Expander](https://github.com/huahai0202/HoverFolderExpander). FolderTrail is independently designed and written from scratch with zero copied source code.

Released under the [MIT License](LICENSE).
