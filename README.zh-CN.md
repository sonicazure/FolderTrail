<div align="center">

# 径览 · FolderTrail

**桌面不该被五个资源管理器窗口淹没。**  
**右键轻轻一甩，桌面文件夹如折扇般沿径展开——原创书签 Folio 界面、原生文档速览、多窗钉选对照、拼音盲打秒筛、放手即收。**

<p>
  <a href="README.md">English</a> ·
  <a href="README.zh-CN.md">简体中文</a> ·
  <a href="../../releases">下载发行版</a> ·
  <a href="CHANGELOG.md">更新日志</a>
</p>

<p>
  <img src="https://img.shields.io/badge/Windows-10%20%2F%2011%20(x64)-0078D4?style=flat-square" alt="Windows 10/11 x64" />
  <img src="https://img.shields.io/badge/.NET-10%20WPF-512BD4?style=flat-square" alt=".NET 10 WPF" />
  <img src="https://img.shields.io/badge/Portable-单文件绿色便携-2A84CF?style=flat-square" alt="Single-file Portable" />
  <img src="https://img.shields.io/badge/Dependencies-零第三方%20NuGet-16A34A?style=flat-square" alt="Zero Dependencies" />
  <img src="https://img.shields.io/badge/Languages-10%20种内置语言-D89C3A?style=flat-square" alt="10 Languages" />
  <img src="https://img.shields.io/badge/License-MIT-64748B?style=flat-square" alt="MIT License" />
</p>

<img src="assets/showcase/hero-folio-showcase.gif" alt="径览 FolderTrail 全新书签 Folio 旗舰界面多主题多层级联演示" width="840" />

</div>

---

## 为什么做径览？

你正在赶一份方案、写论文或写代码，只需要取用桌面项目文件夹里**深藏三四层的一份 PDF、一张参考图，或者一份表格**。

传统的 Windows 动作总是打断心流：
> 最小化手头工作 → 双击文件夹 A → 双击子文件夹 B → 双击子文件夹 C → 在一堆相似文件名里轮流双击确认 → 用完再关掉占满半个屏幕的四个资源管理器窗口 → 回头已经忘了刚才写到哪。

**换上径览（FolderTrail），只需一次顺手的鼠标滑移：**  
不切换窗口、不污染任务栏、不改动系统原设置——沿路径一眼穿透多层目录，看完即收，心流零中断。

---

## 核心功能全景

### 1. 原创「书签 · Folio」独立界面与四向折返级联

彻底跳出传统平头矩形弹窗的刻板套路，采用专为多层目录打造的**一体化连续贝塞尔 S 曲线耳标轮廓**：

- **自适应文件夹耳标 + 凹槽悬浮药丸**：目录名独占左上耳标并随名称长度智能伸缩，三态图钉 / 更多 / 关闭按钮收进右上凹槽无双环同心胶囊，垂直有效浏览视野大幅提升。
- **光学方向描边与动态景深**：顶光渐变描边配 1px 顶缘高光；当前焦点层清亮突出，上游母层自动收敛投影并柔化非路径项，右上药丸安静退隐、近身唤醒，唯独**已展开的活动路径行**以柔光背板 + 行尾微光圆点持续贯通。
- **四向自由折返 + 悬停走廊保护**：在桌面任意文件夹（或 `.lnk` 快捷方式）上按住**右键 / 中键 / 双键**向任意方向轻轻一甩即可展开；悬停子文件夹逐层铺开（内置**悬停走廊保护**，斜向移往子面板绝不误触）；靠屏幕边缘时，**右键拖动子文件夹**、**左键拖动耳标**或按 **`Alt + 方向键`** 即可将任意后续层级折向空旷一侧。

<p align="center">
  <img src="assets/showcase/folio-cascade-split.png" alt="书签 Folio 浅色与深色四向折返级联对比" width="880" />
</p>

---

### 2. 四套清透流体方向手势皮肤

每一次桌面拖出与面板内定向展开，都有细腻跟手的轻量矢量流体反馈——透明无底板、不抢焦点、不拦截输入，高刷屏（60–144 Hz）同样丝滑：

- **星轨弦弧（Orbital Arc）** · **晨露琉璃（Glass Dew）** · **空心水膜（Hollow Halo）** · **潮汐光弓（Tidal Bow）** 四套皮肤随心切换，并与全局三套色系实时联动。
- 支持自定义**触发按键**（右键 / 中键 / 双键）、**长按提示时间**、**面板内悬停延迟**与**移开后自动收起倒计时**。

<p align="center">
  <img src="assets/showcase/gesture-skins.gif" alt="四套流体方向手势皮肤与四向展开动效演示" width="600" />
</p>
<p align="center">
  <img src="assets/showcase/gesture-skins.png" alt="星轨弦弧、晨露琉璃、空心水膜、潮汐光弓四套手势皮肤总览" width="840" />
</p>

---

### 3. 悬停 `Space` 原生速览 × 多开独立悬浮对照小窗

分不清 `方案终版_v3.pdf` 和 `方案修改_v4.pdf` 哪个才是你要的？鼠标指上去按一下 **`Space`**（或点击中键），无需等待重型软件冷启动：

- **全格式原生预览**：支持图片、代码/纯文本、**Windows 原生 PDF / Word / PowerPoint / Excel 预览**及 Shell 缩略图，内置一键复制、外部打开与无闪烁缩放保护。
- **一键钉选多窗对照**：点击速览窗口右上角**图钉**，即可脱离目录链化作可自由拖拽、调整大小的**独立桌面悬浮窗**（支持「贴桌面层 / 全局置顶」切换，最多同时钉选 **10 个**），写稿、查表、核对多份文档彻底告别反复 `Alt + Tab`。

<p align="center">
  <img src="assets/showcase/quick-preview-pin.png" alt="原生快速预览与独立钉选悬浮对照小窗" width="700" />
</p>

---

### 4. 双视图虚拟化浏览：列表扩展名微标 × 四列图标网格

同一套流畅的书签容器，兼顾深度文档检索与视觉素材扫视：

- **列表视图（默认开启扩展名微标）**：清晰展示长文件名，右侧附低对比度的优雅扩展名标签（`PDF` / `MD` / `PNG` / `TXT` 等）与文件夹纤细引导 `›`，底部静默尾栏以原生日用字体清晰标注父级脉络与项数 / 多选计数。
- **四列图标网格**：一键切换大图标网格，方便快速扫视设计稿、照片与常用入口。
- **大目录顺滑引擎**：虚拟化行回收、后台目录静默预取、异步精确 Shell 图标补全，上千文件目录依然秒开跟手。

<p align="center">
  <img src="assets/showcase/views-list-vs-grid.png" alt="列表视图与四列图标网格双视图对比" width="880" />
</p>

---

### 5. 拖拽移入、持久化手动排序与无惧失误的 `Ctrl + Z` 组合撤销

不只是“看文件夹”，更是顺手的桌面轻量文件工作台：

- **双语义拖拽落点**：拖到子文件夹中央高亮表示**移入**（悬停片刻支持弹簧自动展开深层目标文件夹）；拖到条目边缘浮现带圆端点的**插入虚线**，放下即保存**独立持久化手动排序**（支持文件夹置顶优先，且绝不破坏 Windows 资源管理器原有排列）。
- **全套原生文件操作**：`F2` **原位行内重命名**、新建文件夹、`Ctrl + C / X / V` 复制剪切粘贴、`Delete` 移入回收站、按名称 / 修改时间 / 类型 / 大小 / 手动顺序切换排序，支持直通 Windows 原生系统右键菜单及原生同名冲突 / 进度弹窗。
- **组合级 `Ctrl + Z` 撤销**：文件移动、复制、重命名、回收站删除与同层手动排序全部纳入同一条撤销栈——改乱了随时一键原样退回。

<p align="center">
  <img src="assets/showcase/manual-order-drag.png" alt="列表水平圆点虚线与四列网格垂直圆点虚线手动排序演示" width="760" />
</p>

---

### 6. 零占用拼音首字母实时筛选、全键盘流、三态置顶与全局复径

目录里塞了上百份文档，手无需离开键盘即可精准直达：

- **直接打字即筛（原生兼容中文输入法）**：展开任意面板后直接键入字符，耳标正下方平滑浮现筛选条（始终保留耳标上的当前目录名）；支持**子串匹配 + 中文拼音首字母**（敲 `xmjh` 瞬间命中「项目计划」）与空格分词多条件交集，完整隔离 Windows TSF 中文输入法候选框，绝不误触快捷键。
- **三态面板钉选（`Ctrl + P` 或点击药丸图钉）**：在「未钉住 → 贴桌面层 → 全局置顶」间自由切换；置顶至最前层时图钉切换为无边框实心主题色圆片，且耳标顶缘同步亮起流光弧线（右键图钉一键取消固定）。
- **全局复径（Global Recall）**：在设置中开启后，随时按 **`Alt + Space`**（可改为 `Ctrl + Alt + Space` / `Ctrl + Shift + Space`）将当前展开的整条目录链一键暂隐、随时原地复原——包括每一层的选中状态与滚动位置；打开文件后自动暂隐并在返回入口时无缝恢复路径。

---

### 7. 三套东方雅色 × 极简控制台 × 10 国语言热切换

- **三套高定雅色**：**冰琉（Aqua）**、**暖珀（Amber）**、**素玉（Mist）**，全面支持跟随 Windows 浅色 / 深色系统外观或手动指定，所有打开中的面板、滚动条、托盘菜单与控制台实时联动换肤。
- **内置 10 种主流界面语言**：默认跟随系统语言，在 **设置 → 常规 → 界面语言** 中**即时热切换、无需重启**：  
  `简体中文` · `繁體中文` · `English` · `日本語` · `한국어` · `Español` · `Français` · `Deutsch` · `Português (Brasil)` · `Русский`

<p align="center">
  <img src="assets/showcase/console-and-themes.gif" alt="三套东方雅色浅深主题、交互设置与快捷键控制台动态预览" width="640" />
</p>

---

## 30 秒上手与高频快捷键

1. 运行 `FolderTrail.exe`，在设置中挑选你喜欢的视图（列表 / 四列网格）、色系与语言；关闭设置窗口后自动静默驻留系统托盘。
2. 在桌面任意本地文件夹（或快捷方式）上按住**右键**向任意方向轻轻一滑并松手，即刻呼出第一层书签面板。
3. 鼠标滑过子文件夹继续沿径展开，拿完文件点外部或按 `Esc` 干净收起。

| 场景 | 操作 / 快捷键 |
| --- | --- |
| 桌面拖出文件夹 | 右键拖出（支持在设置切换中键或双键） |
| 改变面板展开方向 | 右键拖动子文件夹 / 左键拖动耳标 / `悬停 + Alt + 方向键` |
| 原生轻掠速览 | `悬停 + Space` 或 鼠标中键 |
| 三态固定面板（贴桌面 → 全局置顶 → 取消） | `Ctrl + P` 或点击药丸图钉（右键图钉直接取消） |
| 即时筛选（支持中文拼音首字母） | 直接键入字符（`Esc` 清空并收起筛选条） |
| 全局复径（暂隐 / 原地恢复整条目录链） | `Alt + Space`（需在设置开启，支持自定义组合键） |
| 打开文件 / 进入子文件夹 | `Enter` / 双击 / `→` |
| 收起最深一层 | `Backspace` |
| 原位行内重命名 / 新建文件夹 | `F2` / `Ctrl + Shift + N` |
| 复制 / 剪切 / 粘贴 / 多选 | `Ctrl + C` / `Ctrl + X` / `Ctrl + V` / `Ctrl`、`Shift`、`Ctrl + A` |
| 移入回收站 / 组合撤销（含手动排序） | `Delete` / `Ctrl + Z` |
| 分层退出（取消手势 → 关速览 → 清筛选 → 收面板） | `Esc` |

---

## 极度克制的工程哲学与安全边界

- **单文件绿色便携 · 零注册表 · 零第三方 NuGet 依赖**：纯 C# / WPF (.NET 10) 与 Win32 / Shell 原生互操作从零独立构建。设置、手动排序与诊断日志全部留在同目录 `data/` 下，不需要时退出托盘直接删掉整个文件夹即可，系统里不留一丝痕迹。
- **零注册表开机静默自启**：可选开启“开机静默自启”，仅在当前用户 `Startup` 文件夹放入一枚纯净快捷方式，关闭开关即刻自动删除。
- **克制的云盘与符号链接策略**：已同步到本地的云盘目录（如 OneDrive 已下载文件夹）顺滑可用；未下载的云端占位文件会清晰标记 `☁`，**速览绝不强制触发后台静默下载**。
- **支持与刻意不接入的范围**：
  - **支持**：Windows 10 / Windows 11 (x64)；桌面本地文件夹、文件夹快捷方式（`.lnk`）及已同步到本地的云盘目录。
  - **刻意不接入**：网络共享路径（UNC）、目录联接/符号链接、未下载云端占位目录，以及系统资源管理器窗口内部（完整保留 Windows 原生鼠标右键体验）。

---

## 下载与安装

前往 **[Releases](../../releases)** 页面按需下载（均由 GitHub Actions 透明构建并附带 `SHA256SUMS.txt` 校验）：

| 安装包 | 体积 | 运行要求 | 推荐人群 |
| --- | --- | --- | --- |
| `FolderTrail-*-win-x64-standalone.zip` | 约 59 MB | Windows 10 / 11 (x64) | **开箱即用（推荐）**，单文件自带 .NET 10 运行时 |
| `FolderTrail-*-win-x64-framework-dependent.zip` | **< 1 MB** | Windows 10 / 11 (x64) + [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) | 追求极致轻量、已安装运行时的用户 |

> **关于 SmartScreen 与安全软件提示**：本项目为个人开源作品，未购买商业代码签名证书，首次运行可能出现 Windows SmartScreen“未知发布者”提示，点击 **更多信息 → 仍要运行** 即可。程序仅在本地使用标准 Windows 低级钩子（`WH_MOUSE_LL` / `WH_KEYBOARD_LL`）识别桌面拖出与快捷键，零联网遥测；也可核对 SHA256 或自行从源码构建。

---

## 从源码构建与自动化验证

环境要求：**Windows 10 / 11** 与 **.NET 10 SDK**。

```powershell
# 运行 117 项核心单元测试并编译 Release
.\build.ps1

# 发布独立单文件版至 ./app/FolderTrail.exe
.\build.ps1 -Publish

# 或发布轻量框架依赖单文件版（< 1 MB）
.\build.ps1 -Publish -FrameworkDependent

# 运行全套自动化验证（真实 WPF 窗口交互 / 原生 Shell 文件操作 / 浏览管线 / 目录读取基准）
.\check-source.ps1 -Mode Window
.\check-source.ps1 -Mode Shell
.\check-source.ps1 -Mode Browse
.\check-source.ps1 -Mode Folder

# 打包并在隔离目录中端到端校验便携 zip 包
.\package.ps1 -Verify
```

---

## 致谢与开源协议

早期交互灵感参考自 [Folder Peek](https://github.com/7nicetoseeu/Folder-Peek) 与 [Hover Folder Expander](https://github.com/huahai0202/HoverFolderExpander)。径览（FolderTrail）在界面设计、交互架构与代码实现上均完全独立从零编写，未复制上述项目的任何源码。

本项目基于 [MIT License](LICENSE) 开源。
