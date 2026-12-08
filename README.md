# WinMacCalendar

macOS / iPadOS 风格的 Windows 桌面日历小组件，采用 WPF + .NET 9 轻量原生方案构建，支持离线使用与 Apple iCloud CalDAV 双向增量同步。

![七种桌面视图（浅色）](Screenshots/桌面组件预览.png)

[查看深色主题预览](Screenshots/桌面组件预览-深色.png) · [查看无日程布局](Screenshots/桌面组件预览-无日程.png) · [下载最新版本 (Releases)](https://github.com/Yummy-He/WinMacCalendar/releases/latest)

---

## 目录

- [主要特性](#主要特性)
- [快速开始](#快速开始)
  - [1. 下载与运行](#1-下载与运行)
  - [2. 日常使用与布局](#2-日常使用与布局)
  - [3. 连接 Apple iCloud 日历](#3-连接-apple-icloud-日历)
  - [4. 订阅节假日与公开日历](#4-订阅节假日与公开日历)
- [隐私与安全](#隐私与安全)
- [开发指南](#开发指南)
  - [技术栈与设计](#技术栈与设计)
  - [项目结构](#项目结构)
  - [本地构建与测试](#本地构建与测试)
  - [自动编译与发布 Release](#自动编译与发布-release)
  - [提交约定](#提交约定)
- [许可证](#许可证)

---

## 主要特性

- **七种 Apple 风格小组件视图**：
  | 视图 | 基础尺寸 | 网格跨度 | 说明 |
  |---|---:|:---:|---|
  | 月历 | `183 × 183` | `1×1` | 紧凑月历网格、今日红圈、初一红线（正月初一两倍粗）；支持逐日农历（尺寸恒定不撑大）与可选标记点；关闭农历时切换为中文月份与无红线公历样式 |
  | 紧凑摘要 | `183 × 183` | `1×1` | 今日优先，单条完整展示（行程/标题/地点/时间），多条自动降密排布 |
  | 大字日期 | `183 × 183` | `1×1` | 极简大号日期 + 平滑矢量竖排农历（关闭农历时自动切换为 `yyyy年M月` + 竖排红字星期），1/2 位日期自动居中对齐 |
  | 双栏摘要 | `395 × 183` | `2×1` | 当天未结束日程优先跨左右两栏排完，余量再按天顺延明天及以后，溢出色条匹配隐藏日程日历色 |
  | 日程列表 | `395 × 395` | `2×2` | 多日完整日程流，含汽车/定位图标、出发与起止时间、首屏智能折叠与滚动查看，内部空白区域均可直接按住拖动 |
  | 双日时间线 | `395 × 395` | `2×2` | 今日弹性 4–7h 时间轴 + 行程虚线圆点 + 实时红线；跨度超 7h 自动延续至第 2 列，否则锚定展示明天 |
  | 四日时间线 | `819 × 395` | `4×2` | 宽屏多日时间轴，同样遵循今日弹性时间窗与未来日程锚定规则，底部超窗日程显示「其他 N 个日程」 |
- **全局农历开关**：
  - 在「设置与布局 → 外观与显示」可一键开启/关闭全局农历；关闭后全部 7 种小组件与日程弹窗自动切换为 Apple 原生公历样式（无农历留白与分隔线）。
- **多小组件 + 矢量缩放 + 可变基准 Apple 网格对齐**：
  - 支持同时在桌面摆放任意多个不同样式的小组件，共享同一份本地缓存与同步引擎；
  - 支持 `60% – 130%` 矢量无损缩放，提供「所有小组件统一大小」开关；
  - 支持以任意小组件（`#1`、`#2`、`#3`…）作为网格基准原点建立 Apple 网格（单元 `183px` + 间距 `29px` = 步距 `212px`，按缩放等比计算），可在设置页点击 `#编号` / 下拉选择框或右键小组件菜单随时切换基准，基准组件被移除时自动回退至标号最小的小组件；拖动松手自动吸附、缩放保持阵型，并支持按网格微调或输入精确像素坐标。
- **精细交互与悬停预览**：
  - 悬停 0.5 秒快速弹出提示；悬停「其他 N 个日程」与全天 `+N` 按钮直接列出被折叠的具体日程明细，日程悬停按「日历·标题 / 时间与行程 / 地点」结构化分行并自动换行；
  - 精细收缩各视图按钮热区，小组件内空白区域均可直接按住拖动。
- **桌面原生贴底与超低内存**：
  - 始终贴合在桌面背景层之上、普通应用窗口之下，不占任务栏与 `Alt+Tab`；
  - 适配 Windows 10 / Windows 11（含 24H2+）点击「显示桌面」（`Win+D`）与速览桌面保持可见，且与系统桌面右键菜单正常互切焦点；
  - 默认采用 WPF 软件渲染（`RenderMode.SoftwareOnly`），免除核显 `D3D9On12 / D3D12` 驱动常驻缓冲，多组件同时运行常驻内存仅约 **12 MB**（静置空闲可低至 ~5 MB）。
- **现代深浅色界面**：
  - 独立前台「设置与布局」窗口、现代圆角右键菜单（含系统托盘右键菜单）、只读日程 Inspector 详情卡片与现代编辑表单，全面适配 Windows 11 深色/浅色主题与原生 DWM 圆角标题栏。
- **iCloud CalDAV 双向增量同步**：
  - 直连 `caldav.icloud.com`（自动支持国区 `icloud.com.cn` 重定向与多日历发现），启动即同步 + 每 60 秒 `sync-token` 增量轮询 + 断网恢复/系统解锁自动重连。
- **日历订阅（节假日 / ICS / `webcal://`）**：
  - 内置 Apple 官方节假日预设（中国大陆节假日含法定调休与二十四节气、香港/台湾/美国/日本节假日），支持在设置页一键订阅，也可粘贴任意公开 `.ics` / `webcal://` 链接；
  - 支持条件增量刷新（`ETag` / `Last-Modified`）、离线缓存、自定义颜色与 Apple 节假日星标（★）样式。
- **自定义本地缓存目录**：
  - 默认存储在 `%LOCALAPPDATA%\WinMacCalendar\calendar.db`，可在「设置 → 常规 → 本地缓存位置」免重启安全热迁移至任意目录或恢复默认。

---

## 快速开始

本节面向**直接使用桌面日历的普通用户**，无需安装任何开发工具。

### 1. 下载与运行

1. 前往 [Releases 页面](https://github.com/Yummy-He/WinMacCalendar/releases/latest) 下载最新版本压缩包（适用于 Windows 10 / Windows 11 x64）：
   - **`WinMacCalendar-v*-win-x64.zip`（推荐，开箱即用）**：自包含版本，内置 .NET 9 运行时与精简 SF Pro / 苹方字体；解压后根目录仅包含 **`WinMacCalendar.exe`**（轻量启动入口）与 **`app/`**（核心程序与运行库），双击根目录的 `WinMacCalendar.exe` 即可运行。
   - **`WinMacCalendar-v*-win-x64-lite.zip`（轻量版）**：同样为极简两项根目录结构（`WinMacCalendar.exe` + `app/`），体积约 4 MB，需系统已安装 [.NET 9 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/9.0)。
2. 将压缩包解压到你希望长期存放的目录（建议不要放在临时下载目录中）。解压后目录结构非常简洁：
   ```text
   WinMacCalendar/
   ├── WinMacCalendar.exe   ← 轻量启动入口（双击即可启动）
   └── app/                 ← 程序本体、运行库与内置字体（请勿删除或分离）
   ```
3. 双击运行根目录的 **`WinMacCalendar.exe`**，桌面右上角即会出现日历小组件，系统托盘也会出现日历图标。

> **开机自启提示**：在「设置与布局 → 常规」中直接开启 **「开机自动启动」** 即可在登录桌面后自动启动。如果使用自定义脚本或任务计划程序，建议触发时机选择「用户登录时」。

### 2. 日常使用与布局

- **打开设置与布局**：右键点击任意小组件，或双击系统托盘中的日历图标。
- **添加/切换多组件与网格基准**：在设置页「小组件与布局」或右键菜单中可自由添加多个不同样式的卡片，支持在空白区域按住拖动摆放、锁定位置、矢量缩放和 Apple 网格吸附对齐，并可随时指定任意 `#编号` 小组件作为网格基准原点。
- **查看、悬停预览与新建日程**：
  - 鼠标悬停日程卡片 0.5 秒可查看多行结构化摘要，悬停「其他 N 个日程」可直接预览被折叠的具体事项；
  - 点击任意日程可弹出只读详情卡片（支持查看完整地点/备注及进入编辑）；
  - 点击月历日期可查看当日全部日程或直接新建；
  - 不连接 iCloud 也可直接作为纯本地离线日历使用，或在「设置 → iCloud 与日历 → 日历订阅」中一键订阅中国大陆节假日等公开 `.ics` 日历。
- **切换外观、农历与缓存位置**：在设置页可切换跟随系统/浅色/深色主题、全局农历显示开关、卡片不透明度、月历标记点以及本地 SQLite 数据库存放位置。

### 3. 连接 Apple iCloud 日历

由于 Apple 安全策略，第三方 CalDAV 客户端**不能直接使用 Apple 账户主密码**，需先在 Apple 官网生成一个「App 专用密码」（不会影响原账户密码，且随时可单独撤销）。

#### 前提条件
- 你的 Apple 账户已开启 **双重认证**（绝大多数账户默认已开启）。
- 在 iPhone / iPad / Mac 的「设置 → Apple 账户 → iCloud」中已开启 **日历** 同步。

#### 生成 App 专用密码
1. 浏览器访问 Apple 账户管理页：https://account.apple.com 并登录你的 Apple 账户（登录时需在受信任设备上点击「允许」并输入 6 位验证码）。
2. 进入 **「登录与安全」**（Sign-In and Security）。
3. 点击 **「App 专用密码」**（App-Specific Passwords），再点击 **「生成 App 专用密码」**（或页面中的 `+` 按钮）。
4. 输入便于识别的名称（例如 `WinMacCalendar`），点击 **「创建」**，按提示再次验证 Apple 账户密码。
5. 页面会显示一串 `xxxx-xxxx-xxxx-xxxx` 格式的 16 位专用密码，**立即复制保存**（弹窗关闭后无法再次查看；如忘记，随时可在同一页面撤销并重新生成）。

#### 在 WinMacCalendar 中连接
1. 右键桌面小组件（或双击系统托盘图标）打开 **「设置与布局」**。
2. 切换到左侧 **「iCloud 与日历」**，点击 **「连接 iCloud 账户…」**（弹窗顶部也内置了 `https://account.apple.com` 一键直达链接）。
3. 填写信息：
   - **Apple 账户邮箱**：输入你的 Apple 账户邮箱（支持主邮箱或 `@icloud.com` 邮箱）。
   - **App 专用密码**：粘贴刚才生成的 `xxxx-xxxx-xxxx-xxxx` 专用密码（输入框内置格式提示与实时校验）。
4. 点击 **「验证账户」**，等待拉取云端日历列表后，勾选需要同步的日历并点击 **「保存选择」** 即可。

> **常见提示**
> - 若验证时提示 `401 Unauthorized`，通常是误填了 Apple 账户主密码、专用密码复制不完整或未开启双重认证。
> - 同步状态与详细报错可在右键菜单悬停提示或「设置 → iCloud 与日历」中查看。

### 4. 订阅节假日与公开日历

无需连接 iCloud 也可直接订阅公开的节假日、课表或赛事日历（只读）：

1. 打开 **「设置与布局」→「iCloud 与日历」→「日历订阅（节假日 / ICS）」**。
2. 点击 **「+ 一键订阅中国大陆节假日」** 即可直接添加 Apple 官方中国大陆节假日（含法定节假日、调休班休与二十四节气，自动展示橙色与 `★` 节假日图标）。
3. 如需添加其他地区节假日或自定义日历，点击 **「+ 添加订阅…」**：
   - 可一键填入内置的 5 套 Apple 官方节假日预设（中国大陆 / 香港 / 台湾 / 美国 / 日本）；
   - 或直接粘贴任意公开的 `https://` / `webcal://` `.ics` 链接，自定义名称、颜色及是否按节假日星标样式展示。
4. 订阅内容会自动缓存在本地 SQLite（离线可用，默认每 6 小时按 `ETag` / `Last-Modified` 条件增量刷新），可随时在设置页单条刷新、切换显隐或退订。

---

## 隐私与安全

1. **无第三方中转服务器**：仅直连 Apple 官方 iCloud CalDAV 服务器（自动支持 `icloud.com` 与 `icloud.com.cn`）以及你主动添加的公开 `.ics` 订阅源，不经过任何中间服务器，也不采集任何统计或遥测数据。
2. **本机用户级加密**：App 专用密码通过 Windows DPAPI（`ProtectedData`, `DataProtectionScope.CurrentUser`）绑定当前 Windows 账户加密后存放在本地数据库中，不会以明文落盘。
3. **离线完整可用**：全量 `.ics` 日程数据保存在本地 SQLite 中，断网时照常展示与编辑；恢复联网或解锁桌面后自动同步本地更改（版本冲突以 iCloud 服务端为准）。

---

## 开发指南

本节面向**希望自行编译、修改源码、运行测试或二次发版的开发者**。

### 技术栈与设计

| 层 | 技术 |
|---|---|
| 运行时 | .NET 9.0 (`net9.0-windows`) / C# 12 |
| UI 框架 | WPF + Win32 P/Invoke（桌面双锚点钉住、DWM 深浅色标题栏与圆角） |
| 本地存储 | SQLite (`Microsoft.Data.Sqlite`) |
| 日历解析与同步 | `Ical.Net` + CalDAV (RFC 4791) 直连 iCloud |
| 凭证安全 | Windows DPAPI (`ProtectedData`, `CurrentUser`) |
| 农历计算 | 离线 `ChineseLunisolarCalendar`（无需网络） |

**关键实现约定**：
1. **桌面钉住**：桌面小组件使用 `WS_EX_TOOLWINDOW` + `ShowActivated = false` + `DWMWA_EXCLUDED_FROM_PEEK`，参考 Rainmeter 双隐藏锚点方案配合 `EVENT_SYSTEM_FOREGROUND` 监听，精准识别系统「显示桌面」（`Win+D`）状态：平时位于 `HWND_BOTTOM`，进入显示桌面时自动置于最底层置顶窗口之后、抬升桌面之前；设置窗口与日程弹窗为独立普通前台窗口，不受底层小组件层级牵连。
2. **轻量与低内存优化**：启用 WPF 进程级软件渲染（`RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly`）避免在 Intel 新核显上触发 `D3D9On12 → D3D12` 驱动预分配大块常驻缓冲，并配合静态复用画刷/控件模板、按需局部重绘、非重复历史 `.ics` 快速预筛与温和工作集整理。
3. **字体策略**：
   - `Resources/Fonts/`（约 3.5 MB）：无损子集化后的 `SF Pro`（数字/拉丁/符号）与 `PingFang SC`（GB2312 全部 6,763 个简体汉字 + 农历/标点），随程序打包至 `app/Fonts/` 直接内存映射加载（零托管堆拷贝）；极罕见生僻字由系统字体自动补齐。
   - `SourceFonts/`：保留原始完整字体用于后续重新生成子集，**不打包进构建或发布产物**。

### 项目结构

```text
WinMacCalendar/
├── WinMacCalendar.csproj        — 项目配置 (.NET 9 WPF)
├── LICENSE                      — Mozilla Public License 2.0 (MPL-2.0) 开源许可证
├── App.xaml / App.xaml.cs       — 应用入口、单实例检测与自定义缓存路径引导
├── MainWindow.cs                — 主小组件、多组件布局/网格引擎、同步调度与托盘菜单
├── Widget/
│   ├── CalendarCard.cs          — 卡片外框、月历与大字日期、静态模板/画刷缓存
│   ├── AgendaViews.cs           — 紧凑摘要、双栏摘要与日程列表
│   ├── TimelineViews.cs         — 双日/四日时间线与行程圆点绘制
│   ├── WidgetWindow.cs          — 额外桌面小组件窗口与多组件配置模型
│   ├── SettingsWindow.cs        — 现代化独立设置与布局窗口
│   ├── Dialogs.cs               — 只读日程 Inspector、编辑表单、当日日程与 iCloud 连接弹窗
│   └── WidgetFonts.cs           — 内置 SF Pro / PingFang SC 字体加载
├── Themes/
│   ├── ModernStyles.xaml        — 全局深浅色现代圆角控件样式
│   └── ThemeResources.cs        — 双主题调色板与样式静态缓存
├── CalDAV/ICloud.cs             — iCloud CalDAV 发现与双向增量同步
├── Storage/CalendarStore.cs     — SQLite 持久化与零重启热迁移
├── Services/
│   ├── Events.cs                — ICS 预筛、展开（含地点/备注/重复/行程/节假日）与写回
│   ├── Subscriptions.cs         — 公开 ICS / webcal 日历订阅抓取、条件缓存与官方节假日预设
│   ├── Dates.cs                 — 农历月日与星期计算
│   ├── CalendarSource.cs        — 日历源与色彩归一化
│   └── Desktop.cs               — Win32 桌面双锚点钉住、DWM 外观、开机自启与内存整理
├── Launcher/
│   └── Launcher.cs              — 根目录轻量启动器（~15 KB，拉起 app/WinMacCalendar.exe 后立即退出）
├── scripts/
│   └── publish-layout.ps1       — 统一发布脚本（生成根目录仅含 WinMacCalendar.exe + app/ 的整洁结构）
├── Resources/
│   ├── Calendar.ico             — 应用与托盘图标
│   └── Fonts/                   — 精简子集字体（随构建与发布打包）
├── SourceFonts/                 — 原始完整字体归档（不打包进程序）
├── Screenshots/                 — 七种视图浅色 / 深色 / 无日程预览图
├── tests/                       — 单元测试、视图渲染校验与真实窗口交互测试
└── .github/workflows/
    └── release.yml              — GitHub Actions 自动编译打包与发布 Release 流水线
```

### 本地构建与测试

**环境要求**：Windows 10/11 + [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0)（未全局安装时也可使用工作区内的 `.\.dotnet\dotnet.exe`）。

在项目根目录下执行：

```powershell
# 构建
dotnet build WinMacCalendar.csproj

# 运行完整测试套件（农历、同步模拟、热迁移、7 视图、菜单边界与布局对照断言）
dotnet run --project tests/CalendarChecks.csproj

# 运行真实窗口端到端交互测试
dotnet run --project tests/CalendarChecks.csproj -- --desktop
dotnet run --project tests/CalendarChecks.csproj -- --desktop-multi

# 发布 win-x64 自包含版本（输出目录仅包含根目录 WinMacCalendar.exe 与 app/）
pwsh -NoProfile -File scripts/publish-layout.ps1 -OutDir publish/win-x64 -SelfContained true
```

发布完成后运行 `publish/win-x64/WinMacCalendar.exe` 即可启动桌面日历。

### 自动编译与发布 Release

仓库已内置 GitHub Actions 流水线（[.github/workflows/release.yml](.github/workflows/release.yml)）：

- **推送标签自动发版**：更新 `WinMacCalendar.csproj` 中的版本号并提交后，打上 `v*` 标签并推送（如 `git tag -a v1.3.0 -m "v1.3.0" && git push origin v1.3.0`），GitHub 云端将自动编译并在 Releases 页面发布：
  - `WinMacCalendar-<tag>-win-x64.zip`（自包含版，解压后仅含根目录 `WinMacCalendar.exe` 与 `app/`，开箱即用）
  - `WinMacCalendar-<tag>-win-x64-lite.zip`（轻量框架依赖版，同样为 `WinMacCalendar.exe` + `app/` 结构，需本机有 .NET 9 Desktop Runtime）
  - `SHA256SUMS.txt`（SHA-256 校验和）
- **手动重新触发**：也可在仓库 **Actions → Build & Release → Run workflow** 中输入已有标签名手动触发打包与附件更新。

### 提交约定

提交信息使用中文，格式为 `类型: 简述`（`feat:` / `fix:` / `refactor:` / `style:` / `docs:` / `ci:` / `chore:`）。

---

## 许可证

本项目源代码基于 **[Mozilla Public License 2.0 (MPL-2.0)](LICENSE)** 协议开源。

- 允许个人及商业用途的自由使用、修改与分发；若修改了本项目的受许可源文件，需将修改后的对应源文件同样以 MPL-2.0 协议开源。
- 仓库中包含的字体文件（`SF Pro` / `PingFang SC`）版权归 Apple Inc. 所有，不适用 MPL-2.0 协议，仅用于界面排版展示；如需自行分发衍生版本，请遵循相关字体授权或替换为其他开源字体。
