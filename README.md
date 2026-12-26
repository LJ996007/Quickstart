# Quickstart

![Platform](https://img.shields.io/badge/platform-Windows-blue)
![.NET](https://img.shields.io/badge/.NET-10.0-purple)
![Version](https://img.shields.io/badge/version-1.0.31-green)
![License](https://img.shields.io/github/license/LJ996007/Quickstart)
![Release](https://img.shields.io/github/v/release/LJ996007/Quickstart)

Quickstart 是一个常驻系统托盘 / 菜单栏的快捷启动与效率工具。

它不只是收藏夹：把**常用路径、网页、固定文本**收在一起，再用**右键拖动手势**在任意窗口秒级呼出。Windows 版还把 **AI 动作、Everything 搜索、截图 OCR、剪贴板历史、粘贴为纯文本** 接进同一套左滑手势里，尽量少点几下就能干完事。

当前主线版本：**Windows 1.0.31**（.NET 10 / WinForms）。

---

## 快速开始

### Windows

1. 从 [Releases](https://github.com/LJ996007/Quickstart/releases) 下载最新 `Quickstart.exe`（单文件、自包含，一般无需安装）。
2. 双击运行，程序出现在系统托盘。
3. **左键**点托盘图标打开主界面；或按住**鼠标右键向右拖**呼出启动器；松开右键后面板停留，左键点击条目执行。

> **环境**：Windows 10/11。发布版已自带运行时，无需再装 .NET。  
> 调试可用环境变量 `QUICKSTART_PERF=1`，启动打点会写到 `%LOCALAPPDATA%\Quickstart\startup-trace.log`。


## 软件功能

### 1. 托盘常驻，多种呼出方式

- Windows：系统托盘。
- 点击托盘 / 菜单栏打开主弹窗。
- **全局快捷键**（设置里配置，例如 `Ctrl+Shift+Space`；留空禁用）。
- **搜索条快捷键**：默认单独轻按两次 Ctrl，与中键呼出同一个搜索条。在设置 → 快捷启动 → 搜索条中输入组合键可自定义，留空禁用，填写“双击 Ctrl”恢复默认。点击“最近目录”查看三级路径。
- **本地文件搜索快捷键**：默认 `Ctrl+Alt+Space`；若默认组合被占用，依次尝试 `Ctrl+Shift+Space`、`Ctrl+Alt+F`，成功后保存并提示实际组合。在设置 → 快捷启动中可修改或留空禁用，自定义组合不会自动替换。快捷键冲突不影响中键面板、托盘菜单和对话框底栏。
- **鼠标中键单击**：在光标附近打开圆角搜索条，可拖动「最近目录」左边的点阵握柄移动窗口。输入关键词后，同一窗口显示实时结果和匹配的应用快捷方式。按 ↓ 选择、Enter 打开。单击文件打开独立预览窗口，可用 ↑ / ↓ 连续预览。按空格单独显示预览。按 Esc 先收起预览，再按一次关闭搜索。
- **右键拖动手势**（可开关，可调触发距离与垂直容差）：
  - **向右拖** → 快捷启动主弹窗（收藏 / 最近 / 剪贴板历史）
  - **向左拖** → 动作面板（AI Prompt、Skill、工具），或配置为直接 Everything 搜索选中文本
- 二次启动会唤起已运行实例；支持 `--add`、`quickstart://` 协议、`--settings`。

### 2. 一个入口管理四类收藏

- **文件夹**：工作目录、项目、下载、素材等。
- **文件**：文档、表格、脚本、exe 等。
- **网页**：后台、文档、搜索入口；可抓取 favicon，也支持自定义图标。
- **文本**：邮箱、命令片段、模板回复、提示词等，点击即复制。

主界面按类型分栏，右侧按**分组**筛选；支持中文子串 + **拼音首字母**搜索。

### 3. Windows 主弹窗不止「收藏」

右滑主弹窗（Windows）常见标签包括：

| 标签 | 内容 |
|------|------|
| 文件夹 / 文件 / 网页 / 文本 | 你的收藏条目 |
| **最近** | 读取 Windows「最近使用」快捷方式（文档为主；资源管理器纯浏览文件夹不一定进系统 Recent） |
| **历史** | 系统**剪贴板文本历史**：自动入队、去重、可选落盘；左键点选 → 以纯文本再次写入剪贴板 |

列表可「记住上次标签和分组」、可按最近使用排序。

### 4. 按类型做最合适的动作

- 文件夹：Total Commander / 资源管理器 / Directory Opus（可设默认，右键可临时换；Opus 走 `dopusrt` 在现有窗口新标签打开）。
- 文件：系统默认程序打开；可在资源管理器中定位。
- 网页：浏览器打开 / 复制网址。
- 文本 / 剪贴板历史：复制为纯文本并提示「已复制」。

### 5. 低成本添加条目

- 主界面手动新增、编辑。
- 文件/文件夹**拖进**主界面。
- Windows 资源管理器右键「添加到 Quickstart」（可关）。
- 命令行：`Quickstart.exe --add <path>`（单实例会转发给已运行进程）。
- 浏览器**一键添加书签脚本** + 自定义协议 `quickstart://add-url?...`。

### 6. 左滑动作面板（Windows 重点）

按住右键**向左拖**，默认弹出紧凑双栏动作面板（内容自适应高度，带「最近使用」）：

**Prompt / Skill（AI）**

- 多服务商（默认预置 DeepSeek / Qwen / GLM 等 OpenAI 兼容接口）。
- 自定义 Prompt 模板（`{文本}` 占位）；目标可以是：
  - **API**：在 AI 面板内流式/展示结果；
  - **网页**：把渲染后的提示词送到配置的网页对话页（如 DeepSeek 网页版）并尽力自动粘贴。
- Skill：多步 Prompt 流水线。
- 可从当前前台窗口捕获选区文本，或读取选中文件内容（有大小上限）。
- API Key 等敏感信息走 **DPAPI** 保护存储，不进明文 `config.json`。

**工具列（可扩展）**

- **粘贴为纯文本**：清洗剪贴板并 Ctrl+V 回手势来源窗口（会去掉末尾多余换行）。
- **Everything 搜索**：用选中文字进入 Quickstart 内置搜索窗口；没有选中文字时可直接输入关键词。后台复用本机 Everything 索引，路径可自动探测。
- **截图 OCR**：框选屏幕区域 → 百度通用文字识别 → 纯文本进剪贴板（密钥同样加密保存）。
- **网页查询工具**：可配置 URL 模板（默认含 Google、政府采购网 site 搜、信用中国 site 搜等），用选中文本打开浏览器。

设置里可将「向左动作」改成：**不弹面板，松手直接 Everything 搜索**。

**内置本地搜索**：按 `Ctrl+Alt+Space`、点主面板底部放大镜，或在主面板/轮盘中按 `Ctrl+F`；托盘菜单和中键面板也提供入口。支持文件或文件夹筛选，每页 100 条。默认智能排序，普通关键词按最近修改时间分批取回候选，每 500 项内综合文件名、最近打开和预览、常用程度及所在目录排序。可切换为按名称、最近修改或大小排序。

输入「北航 评分」可匹配「北航」文件夹里的「评分表.xlsx」，词序不限。轮盘目录勾选「含子目录」后可跨层查找。输入项目编号也能匹配项目目录下的文件，年份后的三位流水号同时匹配前补零的四位写法。使用引号、通配符、ext: 或其他 Everything 语法时保留原表达式。

- `↑ / ↓` 选择结果，`Enter` 打开，`Ctrl+Enter` 定位，结果列表中 `Ctrl+C` 复制完整路径；右键可加入收藏。
- `Ctrl+L` 聚焦搜索框，`F5` 重试，`Esc` 关闭；可点「在 Everything 中打开」切回完整 Everything 界面。
- 需要安装支持 IPC 的 Everything 1.4.1+ 客户端（非 Lite 版），未运行时会尝试后台启动。仅运行 Everything 服务不够；无需开启 HTTP 服务或额外安装 SDK DLL。
- 搜索依赖本机 Everything 索引，Quickstart 不自建磁盘索引。

**文件快速预览**：在内置搜索结果中单击 DOCX、XLSX、XLS、PDF、MD/Markdown 或 PNG/JPG/JPEG/GIF/BMP/WebP/ICO，列表旁直接预览。左滑 Everything、Ctrl+Alt+空格、中键、双 Ctrl 和轮盘目录都使用独立预览窗口，可移动、缩放和置顶。列表中的 ↑ / ↓ 切换文件，手动调整过的预览位置和尺寸会保留。按空格单独显示当前预览，点击最大化按钮可铺满屏幕工作区。点左上角返回列表，双击文件或按 Enter 用默认程序打开。Word 可选中文字复制，也可复制全文；Excel 支持选中单元格/拖选区域后 Ctrl+C，以及复制当前工作表；文字型 PDF 可选中文字后 Ctrl+C。Markdown 支持排版和文字复制（支持本地引用图片）；图片支持适应窗口/原始大小切换及复制图片。本地搜索右上角的「预览」开关控制单击和方向键自动预览，关闭后仍可按空格查看。预览在本机完成，需要 WebView2 Runtime；第一版不支持旧 DOC/WPS/PPT、扫描件 OCR 和超过 64 MB 的文件。复杂排版以原文件为准，Excel 不重新计算公式。开发与验证见 [预览模块说明](Quickstart/OfficePreview/README.md)。

**打开／保存对话框目录助手**：文件对话框出现时，底部自动显示目录小条，不抢走文件名输入焦点。底部四个按钮按最近使用顺序展示目录；空搜索展示最近目录，点击“☆ 收藏”才展开收藏。输入关键词后展示 Everything 文件夹搜索结果，单击结果或按 Enter 跳转。完整目录路径可直接输入并按 Enter。也可用本地搜索快捷键聚焦该小条。

点击目录栏的齿轮，或设置 → 快捷启动 → 对话框目录，可选择 Quickstart、Directory Opus 或两者合并（默认合并去重），并添加、修改、删除 Quickstart 文件夹收藏。Quickstart 收藏与主面板共用；Opus 收藏只读，默认从用户配置的 `ConfigFiles/favorites.ofv` 读取，也可指定其他位置。每次展开收藏重新读取。最近目录记录 Quickstart 打开／跳转的目录，并可读取 Opus 已保存的最近目录及正在访问的源标签；不会记录全部应用中的任意文件访问。Opus 当前目录通过官方 [DOpusRT /info 接口](https://docs.dopus.com/doku.php?id=reference%3Adopusrt_reference) 读取，不新开文件窗口。

- 小条跟随原对话框移动；下方空间不足时放在上方，切换到其他应用或关闭对话框时自动隐藏。右侧 × 暂时隐藏，快捷键可重新呼出。
- 对话框小条只有目录跳转，不调用 Explorer、Directory Opus 或外部 Everything 窗口；普通本地搜索仍保留原来的文件打开功能。若旧版 Quickstart 或 Listary 仍在运行，请先退出，避免继续使用旧版或同时出现两条目录栏。

- 主面板／轮盘中的文件夹收藏也可直接跳转到呼出前的打开／保存对话框；显式选择“打开方式”仍按指定文件管理器打开。
- 保留原文件名，不自动点击“打开”或“保存”。目录失效、原对话框关闭或焦点切走时停止操作并提示。
- 支持标准 Windows 文件对话框及 WPS 本地打开／另存为窗口；已在 WPS 文字 **12.1.0.26885** 实测。WPS 云文档选择页、其他 WPS 组件及不同版本的自定义窗口仍需分别验证。
- 设置 → 快捷启动中的“打开/保存时自动显示目录搜索与收藏栏（含 WPS）”默认开启，可关闭。Quickstart 与目标程序应以相同权限运行。

### 7. 剪贴板历史（Windows）

- 后台监听系统剪贴板文本变化，去重、截断超长内容。
- 右滑主弹窗 → **历史** 标签查看；点击条目即可再次复制为纯文本。
- 设置：**启用**、**最多条数**、**退出后是否落盘**、**清空历史**。  
  落盘路径：`%LOCALAPPDATA%\Quickstart\clipboard-history.json`（与主配置分离）。

### 8. 截图 OCR（Windows）

1. 在[百度智能云](https://console.bce.baidu.com/)创建文字识别应用，取得 API Key / Secret Key。  
2. Quickstart **设置 → 截图 OCR** 填入并启用。  
3. 左滑 → **截图 OCR** → 拖拽框选 → 识别成功后托盘提示，直接 Ctrl+V。

图片会上传至百度 OCR 服务；取消框选不会发请求。免费额度以百度控制台为准。

### 9. 设置页结构（Windows）

| 导航 | 内容 |
|------|------|
| 常规 | TC / DOpus / Everything 路径与检测、默认打开方式、开机启动、资源管理器右键菜单 |
| 快捷启动 | 全局快捷键、右键拖动手势开关、向左动作、触发距离/垂直容差 |
| 列表与工具 | 记住视图、最近优先、网页查询工具管理、书签脚本、协议修复 |
| AI | 进入模型 / Prompt / Skill 配置 |
| 截图 OCR | 开关与百度 AK/SK |
| 剪贴板 | 历史开关、条数、落盘、清空 |
| 程序信息 | 当前版本与应用内更新说明 |

### 10. 使用痕迹

条目与分组会记录最近使用时间，常用的会更容易排到前面（可按设置决定是否按最近使用排序）。

---

## 适合的使用场景

- 多项目目录、脚本目录、交付目录统一入口，并用 TC / DOpus / 资源管理器打开。
- 后台地址、接口文档、测试环境一键打开或浏览器书签丢进收藏。
- 固定话术 / 命令 / 提示词一键复制；剪贴板历史找回刚复制过的纯文本。
- 任意软件里选中文字 → 左滑总结/翻译/解释，或丢给 Everything / 网页站内搜。
- 屏幕上不能选的字 → 截图 OCR 后粘贴。
- 富文本复制后只要纯文本 → 左滑「粘贴为纯文本」。

---

## 仓库结构

```text
Quickstart.sln
├── Quickstart/                 # Windows 客户端（WinForms, net10.0-windows）
│   ├── Program.cs              # 单实例、手势、热键、托盘、IPC
│   ├── Core/                   # 平台侧服务：钩子、剪贴板、OCR 流程、Shell…
│   ├── UI/                     # MainPopup、动作面板、AI、设置等
│   └── Utils/                  # 图标、双缓冲控件、DPI 等
├── Quickstart.Core/            # 跨平台业务：配置、拼音、AI 客户端、协议…
├── scripts/                    # Windows 构建 / 发布脚本
├── installer/                  # Windows Inno Setup
├── docs/                       # 设计与实现笔记（手势、OCR、剪贴板等）
├── debug.cmd / release.cmd     # Windows 本地构建
└── artifacts/                  # 构建输出（仅 debug / release 两个目录）
```

配置目录（Windows）：`%LOCALAPPDATA%\Quickstart\`  
主要文件：`config.json`、可选 `clipboard-history.json`、图标缓存、密钥保护数据等。

---

## 本地构建

### Windows

```bash
debug.cmd -Summary "修复预览返回"
release.cmd -SkipInstaller
```

或：

```bash
dotnet build Quickstart.sln
dotnet run --project Quickstart/Quickstart.csproj
dotnet publish Quickstart/Quickstart.csproj -c Release -r win-x64
```

产物约定在 `artifacts/`：

```text
artifacts/
├── debug/                      # 日常编译、测试、调试（不升版本号）
│   ├── versions/               # 可直接运行的 Debug，按生成时间排列
│   ├── checks/                 # 临时测试夹具
│   ├── build/                  # dotnet build 的 Debug 输出
│   └── obj/                    # Debug 中间文件
└── release/                    # 正式编译与发布（只有这里才升版本号）
    ├── vX.Y.Z/win-x64/         # 正式发布物与校验文件
    ├── build/                  # dotnet build 的 Release 输出
    └── obj/                    # Release 中间文件
```

每次生成供试用或审核的 Debug 版，运行 `debug.cmd -Summary "本次实际改动"`。双击脚本会提示输入简述。构建成功后按北京时间归档，目录名固定为 `年-月-日_时分秒_三位序号_改动简述_运行时`，例如 `2026-11-30_174405_001_修复预览返回_win-x64`。同秒同名时序号递增。在 `versions` 中按名称降序排列即可看到最新版。

每版的 `构建记录.md` 记录生成时间、改动和审核状态。多项改动可通过 PowerShell 脚本的 `-Changes` 字符串数组逐条传入。新构建默认为“待审核”，完成审核后在记录里填写结论、日期及验证内容。

`release.cmd` 默认尝试打安装包；只要便携版加 `-SkipInstaller`。

`artifacts/` 顶层只保留 `debug` 和 `release` 两个目录。测试夹具放在 `artifacts/debug/checks/`，不要再新建 `preview`、`publish`、`build` 等顶层目录。


## 命令行与协议

| 用法 | 说明 |
|------|------|
| `Quickstart.exe` | 启动或唤起已运行实例主界面 |
| `Quickstart.exe --add <path>` | 添加文件/文件夹（右键菜单 / IPC） |
| `Quickstart.exe --settings` | 打开设置 |
| `quickstart://add-url?...` | 浏览器书签脚本添加网页 |

---

## 版本与发布

- 当前 Windows 程序版本见 `Quickstart/Quickstart.csproj` 的 `<Version>`（现为 **1.0.31**）。
- 应用内「程序信息」页展示 `AppReleaseNotes` 中的更新列表。
- **Debug 不升版本号**：日常编译、测试、修 bug 都先记到 `docs/UNRELEASED.md`，不改 `<Version>`。
- **需要发版时**：运行 `bump-version.cmd`，会把 `UNRELEASED.md` 的全部条目汇总成新版本说明，更新 csproj / 安装脚本 / README，然后重置变更池。
- **升版后同步 GitHub**：运行 `sync-github.cmd`，自动提交推送、编译 Release、把便携版 / 安装包 / 校验文件上传到 GitHub Releases。
- 完整规则见 [`docs/versioning.md`](./docs/versioning.md)。

近期 Windows 侧已包含（摘要）：右滑「最近」与剪贴板历史、左滑 AI/工具面板与截图 OCR、Everything 与网页查询工具、全局热键与手势参数、Directory Opus 新标签打开修复、启动与鼠标钩子性能优化、设置页导航高亮与稳定性修复等。完整条目以应用内版本说明为准。

---

## 许可证

见仓库 [License](https://github.com/LJ996007/Quickstart) 徽章对应文件。
