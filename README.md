<div align="center">

# FolderTrail · 径览

**Your desktop shouldn't drown in five File Explorer windows.**  
**Flick any desktop folder to cascade through levels like a fan—with an original Folio tab UI, instant native previews, multi-window pinning, type-to-filter, and zero clutter left behind.**

<p>
  <a href="README.md">English</a> ·
  <a href="README.zh-CN.md">简体中文</a> ·
  <a href="../../releases">Downloads</a> ·
  <a href="CHANGELOG.md">Changelog</a>
</p>

<p>
  <img src="https://img.shields.io/badge/Windows-10%20%2F%2011%20(x64)-0078D4?style=flat-square" alt="Windows 10/11 x64" />
  <img src="https://img.shields.io/badge/.NET-10%20WPF-512BD4?style=flat-square" alt=".NET 10 WPF" />
  <img src="https://img.shields.io/badge/Portable-Single--File%20Executable-2A84CF?style=flat-square" alt="Single-file Portable" />
  <img src="https://img.shields.io/badge/Dependencies-Zero%20Third--Party%20NuGet-16A34A?style=flat-square" alt="Zero Dependencies" />
  <img src="https://img.shields.io/badge/Languages-10%20Built--In-D89C3A?style=flat-square" alt="10 Languages" />
  <img src="https://img.shields.io/badge/License-MIT-64748B?style=flat-square" alt="MIT License" />
</p>

<img src="assets/showcase/hero-folio-showcase.gif" alt="FolderTrail original Folio UI multi-level cascade across themes and views" width="840" />

</div>

---

## Why FolderTrail?

You are deep inside a document, a slide deck, or a code editor. All you need is **one PDF, one reference screenshot, or one spreadsheet** buried four folders deep on your desktop.

The traditional Windows ritual breaks your flow every time:
> Minimize what you're doing → double-click Folder A → double-click Folder B → double-click Folder C → open three look-alike files until you find the right one → close four File Explorer windows blocking half your screen → try to remember what you were writing.

**With FolderTrail, it takes a single effortless flick:**  
No window switching, no taskbar clutter, no system modifications—glide straight through nested folders, grab or preview what you need, and let the entire trail vanish cleanly behind you.

---

## Feature Highlights

### 1. Original "Folio" Tab UI & Multi-Direction Cascade

Breaking away from generic flat-top popup cards, FolderTrail features a **signature continuous Bézier S-curve folder tab silhouette**:

- **Adaptive Folder Tab + Recessed Action Pill**: The folder title lives cleanly in an auto-sizing top-left tab, while the Pin / More / Close buttons rest in a concentric borderless pill tucked into the top-right recess—freeing up vertical space for more files.
- **Directional Rim Lighting & Live Depth-of-Field**: A top-lit gradient stroke and 1px inner rim highlight give every panel crisp separation on both light and dark wallpapers. The active focus layer stays sharp and luminous while parent layers softly recede (their action pills dim until your cursor approaches), keeping the **active branch trail** unmistakable all the way back to the desktop.
- **4-Way Bending Cascade + Hover Corridor Protection**: Hold **Right-Click** (or Middle-Click / Both) on any desktop folder or `.lnk` shortcut and flick in any direction. Hover subfolders to cascade outward with built-in diagonal **hover-corridor protection**; when screen edges get tight, **right-drag a subfolder**, **left-drag the tab**, or press **`Alt + Arrow`** to bend any branch into open space.

<p align="center">
  <img src="assets/showcase/folio-cascade-split.png" alt="Folio UI light and dark 4-level cascade comparison" width="880" />
</p>

---

### 2. Four Fluid Directional Gesture Skins

Every desktop drag and in-panel directional flick is guided by weightless, transparent vector fluid motion—never stealing focus or blocking input, tuned for 60–144 Hz displays:

- Switch freely between **Orbital Arc**, **Glass Dew**, **Hollow Halo**, and **Tidal Bow**, each harmonizing automatically with the active color tone.
- Fine-tune your **trigger button** (Right-drag / Middle-drag / Both), **hold threshold**, **subfolder hover delay**, and **auto-hide timeout**.

<p align="center">
  <img src="assets/showcase/gesture-skins.gif" alt="Animated showcase of the four fluid gesture skins across directions" width="600" />
</p>
<p align="center">
  <img src="assets/showcase/gesture-skins.png" alt="Orbital Arc, Glass Dew, Hollow Halo, and Tidal Bow gesture skins" width="840" />
</p>

---

### 3. Hover `Space` Native Quick Preview & Multi-Window Pinning

Not sure whether `Proposal_v3.pdf` or `Proposal_v4.pdf` has the figure you need? Hover over it and press **`Space`** (or Middle-Click)—no waiting for heavy office suites to cold-start:

- **Native Windows Previews**: View images, source code, plain text, **native Windows PDF / Word / PowerPoint / Excel preview handlers**, and shell thumbnails on the spot—complete with one-click Copy, Open Externally, and flicker-free resizing.
- **Detachable Side-by-Side Reference Windows**: Click the **Pin** button on any preview to detach it as a **standalone, draggable, resizable floating window** (ordinary desktop level or Always on Top). Keep up to **10 reference windows** open simultaneously and end Alt+Tab tennis.

<p align="center">
  <img src="assets/showcase/quick-preview-pin.png" alt="Native Quick Preview and standalone pinned floating window" width="700" />
</p>

---

### 4. Dual Virtualized Views: List with Extension Badges & 4-Column Icon Grid

Switch effortlessly between dense filename scanning and visual asset browsing:

- **List View (Extension Badges On by Default)**: Crisp single-line filenames paired with low-noise extension chips (`PDF`, `MD`, `PNG`, `TXT`, etc.), subtle folder chevrons `›`, and a quiet bottom footer displaying parent context and item / selection counts.
- **4-Column Icon Grid**: Large native Shell icons in a clean 4-column grid for rapid visual scanning.
- **Fast on Large Folders**: Virtualized row recycling, background directory prefetching, and deferred exact icon loading keep 1,000+ item folders responsive.

<p align="center">
  <img src="assets/showcase/views-list-vs-grid.png" alt="List view with extension badges vs 4-column icon grid" width="880" />
</p>

---

### 5. Drag-Into, Persistent Manual Order & Fearless `Ctrl + Z` Combined Undo

More than a viewer—a nimble desktop file workbench when you need one:

- **Dual-Intent Drag & Drop**: Drop onto the center of a subfolder to **move/copy inside** (hold briefly to **spring-load** deeper subfolders automatically); drop onto an item edge to reveal a **dotted insertion line** and save a **persistent manual order** (optionally keeping folders first) without touching Windows File Explorer's sort settings.
- **Full Native File Operations**: **`F2` inline rename**, New Folder, `Ctrl + C / X / V`, `Delete` to Recycle Bin, per-folder sorting (Manual / Name / Modified / Type / Size), plus direct access to the native Windows Shell context menu and native conflict/progress dialogs.
- **Combined `Ctrl + Z` Undo**: File moves, copies, renames, recycles, and manual order changes share a unified undo stack—roll back mistakes with total peace of mind.

<p align="center">
  <img src="assets/showcase/manual-order-drag.png" alt="Persistent manual order insertion cues in list and 4-column grid views" width="760" />
</p>

---

### 6. Zero-Footprint Type-to-Filter, Keyboard Flow, 3-State Pinning & Global Recall

Find a needle in a 200-file folder without lifting your hands from the keyboard:

- **Just Start Typing**: Typing while any panel is open slides down an unobtrusive filter bar right beneath the tab (keeping the folder title visible at all times). Supports **substring matching**, **multi-token AND queries**, and **Chinese Pinyin initials** (e.g., `xmjh` matches `项目计划`), with full Windows TSF IME isolation.
- **3-State Panel Pinning (`Ctrl + P` or Pill Pin Button)**: Cycle through *Unpinned → Desktop Layer → Always on Top*. Topmost pin fills the concentric pin button cleanly and lights a subtle accent arc along the tab's top edge (right-click the Pin icon to unpin instantly).
- **Global Recall**: Enable in Settings to stash your entire open trail with **`Alt + Space`** (customizable to `Ctrl + Alt + Space` or `Ctrl + Shift + Space`) and summon it back in place—with exact scroll offsets and selections intact. Opening a file also stashes the trail temporarily so you can resume right where you left off.

---

### 7. Three Signature Palettes, Adaptive Light/Dark & 10 Built-In Languages

- **Three Curated Color Tones**: **Aqua**, **Amber**, and **Mist**, seamlessly adapting to Windows Light and Dark mode (or set manually). Every open panel, scrollbar, tray menu, and settings card updates live.
- **10 Built-In Languages**: Follows your Windows UI language automatically and supports **instant hot-switching without restart** under **Settings → General → Language**:  
  `English` · `简体中文` · `繁體中文` · `日本語` · `한국어` · `Español` · `Français` · `Deutsch` · `Português (Brasil)` · `Русский`

<p align="center">
  <img src="assets/showcase/console-and-themes.gif" alt="Settings console showcasing Aqua, Amber, and Mist palettes in light and dark modes" width="640" />
</p>

---

## 30-Second Quick Start & Shortcuts

1. Run `FolderTrail.exe` to pick your preferred view (List / 4-column Grid), palette, and language. Close the settings window and FolderTrail stays quietly in your system tray.
2. Hold **Right-Click** on any desktop folder (or folder shortcut), flick slightly in any direction, and release to open the first Folio panel.
3. Hover subfolders to cascade deeper; click outside or press `Esc` to dismiss cleanly.

| Action | Gesture / Shortcut |
| --- | --- |
| Expand desktop folder | Right-drag (or Middle-drag / Both — configurable) |
| Bend panel expand direction | Right-drag subfolder / Left-drag tab / `Hover + Alt + Arrow` |
| Native Quick Preview | `Hover + Space` or Middle-Click |
| 3-state panel pin (Desktop → Topmost → Unpin) | `Ctrl + P` or click Pin icon (Right-click Pin to unpin) |
| Instant filter (substring + Pinyin initials) | Just start typing (`Esc` to clear) |
| Global Recall (stash / restore trail) | `Alt + Space` (enable in Settings) |
| Open file / enter subfolder | `Enter` / Double-Click / `→` |
| Collapse deepest level | `Backspace` |
| Inline rename / New folder | `F2` / `Ctrl + Shift + N` |
| Copy / Cut / Paste / Multi-select | `Ctrl + C` / `Ctrl + X` / `Ctrl + V` / `Ctrl`, `Shift`, `Ctrl + A` |
| Recycle / Combined Undo (files + order) | `Delete` / `Ctrl + Z` |
| Layered Escape (gesture → preview → filter → panel) | `Esc` |

---

## Engineering Principles & Safe Scope

- **100% Portable · Zero Registry Writes · Zero Third-Party NuGet Dependencies**: Built from scratch in pure C# / WPF (.NET 10) and Win32/Shell interop. Settings, manual orders, and diagnostics live strictly inside `./data/`. To uninstall, quit from the tray and delete the folder.
- **Registry-Free Silent Startup**: Optional launch-at-sign-in places a single plain `.lnk` shortcut in your user `Startup` folder—removed immediately when toggled off.
- **Respectful Cloud & Link Handling**: Locally hydrated cloud folders (such as synced OneDrive folders) browse smoothly; unhydrated cloud placeholders display a `☁` badge and **previews never force background downloads**.
- **Scope**:
  - **Supported**: Windows 10 / Windows 11 (x64); local desktop folders, folder shortcuts (`.lnk`), and locally synced cloud directories.
  - **Intentionally Out of Scope**: Network shares (UNC), directory junctions/symlinks, unhydrated cloud-only directories, and drag triggers inside Windows File Explorer windows (Explorer keeps its native right-click behavior).

---

## Download

Visit the **[Releases](../../releases)** page to download (transparently built via GitHub Actions with `SHA256SUMS.txt`):

| Package | Size | Requirements | Best For |
| --- | --- | --- | --- |
| `FolderTrail-*-win-x64-standalone.zip` | ~59 MB | Windows 10 / 11 (x64) | **Zero setup (Recommended)** — single self-contained `.exe` with .NET 10 runtime |
| `FolderTrail-*-win-x64-framework-dependent.zip` | **< 1 MB** | Windows 10 / 11 (x64) + [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) | Minimal footprint on machines with .NET 10 Desktop Runtime |

> **SmartScreen & Antivirus Note**: As an independent open-source project without a commercial code-signing certificate, Windows SmartScreen may show an *"Unknown publisher"* prompt on first launch (click **More info → Run anyway**). FolderTrail uses standard local Windows low-level hooks (`WH_MOUSE_LL` / `WH_KEYBOARD_LL`) solely for desktop drag gestures and hotkeys, with zero network telemetry. You can verify `SHA256SUMS.txt` or build directly from source.

---

## Build & Verify from Source

Requirements: **Windows 10 / 11** and **.NET 10 SDK**.

```powershell
# Run 117 core unit checks and build Release
.\build.ps1

# Publish standalone single-file executable to ./app/FolderTrail.exe
.\build.ps1 -Publish

# Or publish lightweight (< 1 MB) framework-dependent single-file executable
.\build.ps1 -Publish -FrameworkDependent

# Run full automated checks (real WPF windows / native Shell ops / browsing pipeline / folder benchmarks)
.\check-source.ps1 -Mode Window
.\check-source.ps1 -Mode Shell
.\check-source.ps1 -Mode Browse
.\check-source.ps1 -Mode Folder

# Package and verify an isolated portable zip archive
.\package.ps1 -Verify
```

---

## Acknowledgements & License

Early interaction inspiration was drawn from [Folder Peek](https://github.com/7nicetoseeu/Folder-Peek) and [Hover Folder Expander](https://github.com/huahai0202/HoverFolderExpander). FolderTrail is independently designed and written from scratch—including its original Folio interface—with zero copied source code.

Released under the [MIT License](LICENSE).
