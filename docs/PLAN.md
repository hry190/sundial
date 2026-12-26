# 时轨 TimeRail · 游戏/应用时长记录工具 · 项目计划

> 一句话：一个**本地优先、完全免费**的开源游戏时长工具 —— Windows + Android 双端，**三层时长数据**：① 平台官方数据（Steam 等免费接口直接读取，天然跨设备）；② 本地自测会话（覆盖一切程序和没有官方数据的平台，双端自动同步）；③ 手动导入/修正。能**主动发现新游戏**（Steam / Epic / 独立 exe / 安卓 APK），也支持**手动添加 exe/目录规则、改名、库内搜索**兜底，最终开源到 GitHub。

- 状态：规划阶段 v3（v2：平台官方时长数据源；v3：定名 TimeRail，并入手动管理与自定义分类需求）。**另见 `docs/PLAN-REVIEW.md`（外部评审，效力等同本文档，冲突处以评审为准）——其中 P0-2（睡眠/时钟兜底）与 P0-4（稳定 app_key）已在 Windows 端落地，M4/M5 顺序已按评审 P1-1 对调。**
- 日期：2026-12-26
- 目标平台：Windows 10/11（x64）、Android 8.0+（API 26+）
- 成本约束：**总预算 ¥0**，不依赖任何付费云服务

---

## 1. 需求分析

### 1.1 核心需求

| # | 需求 | 说明 |
|---|------|------|
| R1 | 自动记录程序使用时长 | Windows 端记录前台应用占用时间；Android 端记录应用前台时间；含游戏 |
| R2 | 主动检测游戏下载/安装 | 新游戏装好即自动进入"游戏库"，无需手动添加 |
| R3 | 覆盖非 Steam 游戏 | 独立下载的 exe 游戏（安装包/绿色版）、安卓 APK 游戏都要能识别 |
| **R4** | **读取平台官方时长数据** | 直接读取 Steam 等平台统计的"游戏总时长"（官方数字更权威）；GOG 可选接入；Epic 不接入（无公开接口），由自测覆盖 |
| R5 | 双端数据互通 | 自测数据 PC↔手机同步合并，**零额外支出**；平台官方数据天然跨设备（各端直接拉取） |
| R6 | 统计展示 | 日/周/月报表、游戏 vs 应用、**自定义分类**、趋势图表；官方总时长 + 本地日明细合并展示 |
| R7 | 手动管理游戏库 | 库内搜索/筛选；编辑名称/分类/别名/图标；**手动添加 exe 或目录监控规则**——自动发现遗漏的游戏也能手动登记并计时 |
| R8 | 自定义分类（学 Steam） | 用户自建分类、自定义类名；一个游戏可属多个分类；Steam 官方类型标签自动预填建议；统计按分类汇总 |
| R9 | 开源发布 | GitHub 开源、CI 构建、双语 README、规范的社区文件 |

### 1.2 约束与原则

- **隐私第一**：自测数据默认只存本地；只采集"哪个程序、何时开始、何时结束"，**不采集窗口内容、不截屏**；同步数据端到端加密；无任何遥测。平台 API 密钥只在本地加密存储，绝不进同步通道。
- **零成本**：Steam Web API key 免费申请；同步方案只用「设备间直连」和「用户自有免费存储（WebDAV）」。
- **省电省资源**：Android 端不用常驻前台服务；Windows 端目标常驻内存 < 80 MB。
- **失败可降级**：识别不准时以**用户手动归类**为准，自动判定只做预填建议；平台接口失败时自测数据兜底。
- **离线可用**：完全断网时自测记录、本地统计功能不受任何影响（平台数据刷新顺延）。

### 1.3 v1 明确不做（控制范围）

- iOS / macOS / Linux 客户端
- 浏览器内具体网页时长（只记浏览器整体）
- 官方云服务 / 账号体系 / 多用户
- 跨设备"同一游戏"自动合并（先做手动关联，后期再自动）
- PlayStation / Xbox 官方时长接入（列入 v2 调研，见 §5.3）

---

## 2. 竞品与差异化定位

| 产品 | 平台 | 价格 | 同步 | 短板 |
|------|------|------|------|------|
| ActivityWatch（开源） | Win/Android | 免费 | 官方同步长期缺位 | 不聚焦游戏、不读平台数据 |
| Exophase / Playnite | Win | 免费 | 无自测同步 | 依赖平台数据或本地库，无双端同步 |
| RescueTime / Toggl | Win 等 | 订阅收费 | 云同步 | 闭源、收费、无游戏场景 |
| 手机自带屏幕时间管理 | 仅手机 | 免费 | 无 | 无 PC 端、无游戏识别 |

**本项目差异点**：① 游戏为中心（自动发现 + 平台官方时长 + 自测明细三合一）；② 中国网络环境友好的零成本双端同步（局域网直连 + WebDAV）；③ 本地优先、代码可审计、无遥测。

---

## 3. 总体架构

三个端组件 + 一份共享协议：

```
game-time-tracker/                ← 仓库根目录（即本文件夹）
├─ docs/                          计划、同步协议规范、截图
├─ core/                          数据模型 schema + 同步协议测试向量（JSON 黄金文件）
├─ windows/                       .NET 8 解决方案（WPF）
├─ android/                       Kotlin + Compose 项目
├─ server/                        （后期可选）极简自建同步服务，Go 单二进制
└─ .github/workflows/             CI：windows-build / android-build / release
```

```mermaid
flowchart LR
    subgraph Win["Windows 客户端"]
        W1[前台采集器<br/>GetForegroundWindow 轮询] --> W3[(SQLite)]
        W2[游戏发现器<br/>Steam/Epic/GOG/通用安装检测] --> W3
        P1[平台时长接入<br/>Steam Web API<br/>GOG Galaxy 本地库] --> W3
        W3 --> W4[同步引擎]
        W3 --> W5[托盘常驻 + 仪表盘]
    end
    subgraph And["Android 客户端"]
        A1[UsageStatsManager<br/>使用事件采集] --> A3[(Room)]
        A2[新装应用检测<br/>包列表快照 diff] --> A3
        P2[Steam Web API<br/>凭同一 key 直接拉取] --> A3
        A3 --> A4[同步引擎]
        A3 --> A5[Compose 仪表盘]
    end
    W4 <-- "LAN 直连 / WebDAV（可选）<br/>只同步自测会话，端到端加密" --> A4
```

**数据流**：自测采集器产生"会话事件"→ 写本地库；平台接入层定期拉官方时长快照 → 写本地库（仅缓存）；同步引擎只在设备间互拷**自测会话**；各端本地聚合展示。

---

## 4. Windows 端设计（.NET 8 + WPF）

### 4.1 技术选型对比

| 方案 | 优点 | 缺点 | 结论 |
|------|------|------|------|
| **C# / .NET 8 + WPF** | Win32 API 调用顺手、开发快、中文社区熟悉度高、self-contained 单文件发布 | 常驻内存 ~60–80 MB | **采用** |
| Rust + Tauri | 体积小（~10 MB）、现代 | Win32 开发慢、贡献门槛高 | 备选 |
| Electron | 生态大 | 内存大、臃肿，不适合常驻后台 | 否决 |

### 4.2 采集模块（自测时长，R1）

- **前台窗口轮询**：每 1 秒 `GetForegroundWindow` → `GetWindowThreadProcessId` → `OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION)` + `QueryFullProcessImageName` 取进程路径。窗口没变则延长当前会话。
- **空闲切分**：`GetLastInputInfo` 判断无输入超时（默认 5 分钟，设置页可调 3/5/10/15 分钟）→ 当前会话打上 idle 标记并切分，不虚报时长。
- **全屏检测**（游戏信号）：窗口矩形铺满显示器 + `SHQueryUserNotificationState` 返回全屏状态 → 作为"可能是游戏"的加权信号。
- **提权进程兜底**：管理员权限运行的游戏会拒绝读取进程路径 → 退化为"窗口标题匹配已知游戏库"，并在设置里提供可选的"管理员模式运行"开关（文档说明原因）。
- **UWP / Game Pass 游戏**：`ApplicationFrameHost` 承载的窗口用 `GetApplicationUserModelId` 解析包名（排在 M2+）。
- **可靠性**：单实例锁、开机自启（注册表 Run 键）、会话每 10 秒落盘 + 前台切换时落盘，崩溃最多丢 10 秒数据。
- **睡眠/时钟兜底**（评审 P0-2，已实现）：监听 `PowerModeChanged`，系统挂起时切断会话、唤醒后开新会话（睡眠不计时长）；落盘校验 `end >= start` 防 clock 跳变；超 4 小时且无空闲切分的会话标记 `anomaly` 供展示层过滤。

### 4.3 游戏发现模块（R2/R3）

**Steam（覆盖度最高、最规整）**
- 注册表 `HKCU\Software\Valve\Steam` 拿 SteamPath；解析 `config/libraryfolders.vdf` 得到所有库目录。
- 监听每个库 `steamapps/appmanifest_*.acf` 的**新增/修改**（FileSystemWatcher + 60 秒轮询兜底）→ 安装/更新即时被发现。
- 游戏名直接读 manifest 里的 `name` 字段（**离线可用**）；封面图用免费 CDN；"是否真是游戏"用公开接口 `store.steampowered.com/api/appdetails` 补充（无需密钥，有限流 → 缓存 + 退避，拿不到就以本地名为准）。
- 进程归属：进程路径位于 `steamapps/common/<installdir>` 下 → 自动归属该 appid（与平台时长数据天然对齐）。

**Epic / GOG（插件式适配）**
- Epic：监听 `%ProgramData%\Epic\EpicGamesLauncher\Data\Manifests\*.item`（JSON 含 DisplayName / InstallLocation）。
- GOG Galaxy：只读 `%ProgramData%\GOG.com\Galaxy\storage\galaxy-2.0.db`（SQLite；被锁时复制后读）。

**通用检测（覆盖"Steam 上没有的游戏"）**
- 监控用户**下载目录**与常见安装位置：出现安装包（setup/installer 命名、体积阈值）或新的大目录 → 记录待确认。
- 新 exe **首次前台运行** → 弹一次性归类提示：「检测到新程序 X —— 游戏 / 应用 / 忽略」，记住规则（同目录、同发布者不再打扰）。
- 判定策略 = 启发式打分（全屏行为、路径特征、文件元数据）**预填建议**，用户一键确认。

**手动管理（兜底层，R7）——自动发现没接住的游戏也能手动登记**
- **手动添加**：文件选择器选 exe 或整个文件夹 → 自动读文件版本信息（FileDescription/ProductName）并提取图标作默认名 → 入库为游戏，监控规则立即生效。规则两种粒度：**精确 exe 匹配**（绿色版单文件游戏）与**目录匹配**（文件夹下任意 exe 都计入该游戏，处理启动器套壳）。
- **父子进程关联**：经启动器拉起真游戏进程的游戏，规则可开关"父进程存续期间启动的子进程计入同一游戏"，避免 launcher.exe 与游戏本体计时割裂。
- **编辑**：改名（展示名独立于平台官方名，互不覆盖）、归类（内置游戏/应用 + **自定义分类多选**，见 §4.4）、设别名（用于搜索与跨端归组）、换图标。
- **搜索与筛选**：游戏库内按名称/别名模糊搜索，按平台/分类/是否游戏过滤；手动添加前先搜一遍，防止重复登记。
- Android 端：包名自动全覆盖、无需手动加路径；改名/分类/别名编辑同样支持。

### 4.4 分类系统（学习 Steam，R8）

> 进度：自定义分类（创建/重命名/删除、自定义类名、多选归属、侧栏筛选）已于 M1.x 提前落地；官方标签预填排 M2，智能分类排 v1.x。

- **自定义分类**：用户可新建任意分类并自定义类名（如"开放世界""睡前玩玩"），配色/排序可调；一个游戏可同时属于多个分类（标签式多对多，同 Steam 收藏夹），不设"必须唯一"限制。
- **收藏（学 Steam）**：应用可加入收藏（详情页星标 / ⚙ 管理菜单），侧栏"★ 收藏"一键筛选；已提前落地于 M1.x。
- **官方标签预填**：接入 Steam `appdetails` 时顺带取回官方类型（genres/categories），映射为中文建议（"动作""RPG""独立"…）作为推荐分类，一键采纳或忽略——学 Steam"动态分类"的自动归组体验，但建议透明、始终可改。
- **内置维度不变**：平台（Steam/Epic/GOG/独立/安卓）与"游戏/应用"仍是系统自带筛选项，与自定义分类正交。
- **按分类统计**：仪表盘按分类汇总时长（本周各分类占比/趋势），侧栏按分类导航。
- **智能分类（v1.x）**：规则式自动归组（如"平台=Steam 且 近两周有游玩"→ 自动进入分类），对应 Steam 动态收藏集。
- **同步**：分类定义与归属标记参与双端同步，合并用"最后写入优先"（单用户场景足够，冲突概率极低且可手动修正）。

### 4.5 存储与 UI

- SQLite（WAL 模式）+ 轻量 ORM；数据文件放 `%APPDATA%\TimeRail\`。
- UI：托盘图标常驻 + WPF 主窗口仪表盘（今日/本周/本月、游戏 vs 应用、自定义分类汇总、排行榜）+ 分类管理页（新建/改名/配色/排序，游戏详情页多选归类）；图表用 ScottPlot（MIT、轻量）。每个游戏/应用有 **Steam 式独立详情页**：大封面横幅、总/今天/过去两周时长、按天游玩记录，支持**上传自定义封面图片**（存于 `%APPDATA%\TimeRail\covers\`）——已于 M1.x 提前落地。

---

## 5. 平台官方时长数据源（R4 重点，v2 新增）

### 5.1 三层数据模型

| 层 | 来源 | 特点 | 角色 |
|----|------|------|------|
| L1 平台官方 | Steam Web API、GOG Galaxy 本地库 | 权威、是"累计总量"、有平台背书；但**没有按日明细** | 展示"总时长"的权威来源 |
| L2 本地自测 | 双端前台会话记录 | 唯一有**按日/按时段**粒度的来源；覆盖一切程序与无官方数据的游戏（Epic/独立/安卓） | 展示"日/周趋势"和缺失平台的总量补全 |
| L3 手动 | 用户录入 / CSV·JSON 导入 | 兜底与历史数据迁移 | 修正与补漏 |

**展示合并规则**：某游戏有 L1 数据 → 显示官方总时长 + L2 的日明细（两者并存，标注来源）；无 L1 → 总量由 L2 累加。自测会话与平台数据通过对齐键关联（Windows：exe 目录 → Steam appid；Android：Steam 移动库比对），关联不上的就各自独立显示。

### 5.2 各平台可行性结论（2026-12 调研）

| 平台 | 官方时长数据 | 接入方式 | 结论 |
|------|--------------|----------|------|
| **Steam** | ✅ 有，且字段丰富 | Web API `IPlayerService/GetOwnedGames`（免费 API key） | **v1 必做** |
| GOG / GOG Galaxy | ✅ 本地库有，且 Galaxy 集成会把 Steam/Epic/Xbox/PS 等平台时长**聚合进同一 SQLite 库** | 只读 `galaxy-2.0.db`（社区 stats-exporter 已验证可行） | M2 可选项，性价比高 |
| **Epic** | ⚠️ 启动器已显示"游玩时间"，但**无公开文档的 API** | 社区路径（Heroic 逆向接口 / Playnite 本地解析）均不稳定，**用户已决定不强求** | 不接入官方数据；游戏发现照做，时长由自测覆盖 |
| Xbox / PC Game Pass | ⚠️ 部分（Xbox Live 第三方库可查成就与部分统计） | 社区 API，不稳定 | v2 调研 |
| PlayStation | ⚠️ 无开放时长 API | 社区 token 方案，易失效 | v2 调研 |
| WeGame / 网易等国内平台 | ❌ 无公开接口 | — | 自测覆盖 |
| Nintendo Switch | ❌ 无任何接口（仅主机端显示） | — | 手动录入（L3） |
| 安卓（Google Play 游戏） | ❌ 无时长接口 | — | UsageStats 自测覆盖（L2） |

**Steam 接入细节（v1 必做的核心）**
- 用户在 steamcommunity.com/dev/apikey 免费申请 key（一次性，5 分钟），App 里填 `key + 自己的 SteamID`。
- 调用 `GetOwnedGames`（自账号查询——key 与 SteamID 同属一人时可取**全部字段**，资料公开与否不影响；查他人才受隐私限制，而我们没有这个需求）：
  - `playtime_forever`：累计总时长（分钟）——即 Steam 客户端显示的那个数
  - `playtime_2weeks`：近两周时长
  - `playtime_windows / playtime_mac / playtime_linux`：**分系统时长**（2021 年起支持）——正好对应 PC 端
  - `rtime_last_played`：最后游玩时间
- 请求必须带 `include_played_free_games=true`，否则免费游戏（CS2 / Dota2 等）完全查不到（评审 P1-2）；`playtime_windows/mac/linux` 缺失的老数据回退 `playtime_forever`；响应做本地缓存 + 时间戳，避免重复全量拉取。
- 另有 `GetRecentlyPlayedGames` 补充近期数据。配额宽裕（key 级别每日数万次调用），App 每 6 小时或每次启动刷新一次 + 本地缓存，绰绰有余。
- **跨设备**：数据在 Steam 服务器上，PC 端和 Android 端**各自**用同一个 key + SteamID 直接拉取——不需要也不经过我们的同步通道。安卓端装好 App、填一次配置，就能看到与 PC 端一致的 Steam 总时长。

### 5.3 密钥与安全

- API key 等同账号数据读取权限：Windows 用 DPAPI 加密存储，Android 用 Android Keystore；**绝不写入同步数据流**（换设备各自重新填一次）。
- 文档明确告知 key 的用途与权限范围，提供"一键删除本地密钥"。

### 5.4 历史时长：装 PlayLog 之前玩过的时间怎么办

| 场景 | 能否读到 | 方式 |
|------|----------|------|
| Steam 游戏（无论多久前玩的） | ✅ 全量 | 官方 API 的 `playtime_forever` 就是账号累计时长，首次配置 key 后即全部显示 |
| 安卓应用（含游戏） | ✅ 近期可导入 | 系统 UsageStats 本身保留历史聚合（按日约一周、按周/月/年更长），首次安装授权后即可导入为"导入数据" |
| PC 非 Steam 游戏（独立 exe 等） | ❌ 系统没有这类数据 | Windows 不记录每个程序的累计使用时长，无法自动恢复；提供手动录入总时长（L3 层）；后续调研 Windows SRUM 系统库（电池使用统计背后的数据，约可恢复最近 1–2 周每应用使用时间）作为实验性功能 |

---

## 6. Android 端设计（Kotlin + Jetpack Compose）

- **minSdk 26 / targetSdk 最新**；技术栈：Compose + Room + WorkManager + DataStore；图表 Vico。
- **采集**：`UsageStatsManager.queryEvents` 取 `ACTIVITY_RESUMED / ACTIVITY_PAUSED`（旧系统为 MOVE_TO_FOREGROUND/BACKGROUND）事件 → 切成会话。**无网可用、无需常驻服务**：
  - WorkManager 每 15 分钟增量拉取（游标 = 上次事件时间戳）；
  - 打开 App 时立即补采一次。
- 锁屏修剪（评审 P1-4）：部分场景锁屏不产生 `ACTIVITY_PAUSED` 导致会话虚长 → API 30+ 用 `SCREEN_INTERACTIVE / SCREEN_NON_INTERACTIVE` 事件修剪会话边界，API 26–29 用旧屏幕事件常量或按小时聚合兜底；与"数字健康"对比验收时注明统计口径差异（锁屏、分屏、画中画）。
- **首次安装的历史导入**：授权后可查询系统保留的历史聚合（按日约 7 天、按周/月/年更长），把装 App 之前的使用时长导入为"导入数据"（source=imported），不必从零开始。
- **权限**：需要「使用情况访问权」特殊权限（`PACKAGE_USAGE_STATS`）→ 引导跳转系统设置页，附一段"我们只读包名和起止时间"的说明（开源可审计是说服力）。
- **新装应用检测**（对应 PC 端的游戏发现）：
  - 进程存活期：运行期注册 `ACTION_PACKAGE_ADDED / REPLACED` 接收器；
  - 进程不在时：WorkManager 定期对比"已安装包列表快照"，diff 出新装应用（含 `firstInstallTime`）→ 双保险，不漏。
- **游戏判定**：`ApplicationInfo.category == CATEGORY_GAME`（很多游戏不填）→ 启发式预填 → **用户确认为准**。
- **Steam 官方时长**（§5）：Android 端同样可配置 key + SteamID 直接拉取（OkHttp + 简单缓存即可），手机上直接看到 Steam 总时长——跨设备由 Steam 服务器天然保证。
- **国产 ROM 专项**：电池优化白名单 / 自启动权限引导页（一页 checklist：MIUI、ColorOS、HarmonyOS 等），否则后台同步会被杀——这是国内用户的真实痛点。
- 隐私：自测数据本地 Room 库；除用户主动配置的同步与 Steam 拉取外零网络行为。

---

## 7. 数据模型与同步协议（双端互通的核心）

### 7.1 数据模型

```
Device   (id, name, platform, created_at)
App      (id, platform, app_key, name, display_name?, aliases[],
          icon?, is_game, genres[],
          platform_ref: steam_appid | epic_name | gog_id | null,
          source: auto|manual, updated_at)
Category (id, name, color?, sort, source: user|auto, updated_at)
AppCategory(app_id, category_id, updated_at)  ← 多对多，学 Steam 收藏夹
WatchRule(id, device_id, kind: exe|directory, path,
          include_child_processes, app_id)   ← R7 手动监控规则
Session  (id: UUID, device_id, app_id, start_utc, end_utc,
          idle_seconds, source: measured|imported, schema_version)
PlatformSnapshot(platform, app_key, total_minutes, recent_minutes,
                 fetched_at)                ← L1 官方数据快照，仅本地缓存
SyncCursor(device_id, peer_id, transport, cursor)
```

- `app_key` 规范化（评审 P0-4，已实现）：有平台归属用 `steam:<appid>` / `gog:<id>`；独立程序用 `proc:<小写进程名>:<文件大小>`，完整 exe 路径存 `apps.exe_path` 普通字段供重映射；UWP 预留 `uwp:<package_family_name>` 命名空间；Android = 包名。App 记录**按设备**各自维护，展示层再按名称归组（跨设备手动关联，v1 不自动合并）。
- `platform_ref` 是自测数据与平台官方数据（L1↔L2）的对齐键。
- 同步的 Session 事件**自包含**（评审 P0-1）：冗余携带 `app_key` + 展示名快照 + `platform_ref`，接收方无对应 App 记录时以 `source=synced` 建占位行，避免引用悬空。
- 数据保留与聚合（评审 P1-3，M4 前落地）：建每日每应用聚合表供仪表盘/趋势优先查询；明细 Session 保留期可配置（默认 6 个月），过期明细压缩为聚合行，总时长不丢。
- `WatchRule` 仅本设备生效（路径是设备本地的）；改名/别名等编辑作用于本设备条目；**分类定义与归属参与同步**（LWW 合并，见 §4.4）；跨设备同一游戏自动合并仍排 v1.x。
- 同步的基本单位是 **Session 事件日志**（source=measured/imported），UUID 幂等 → 重复收到同一条直接忽略；**PlatformSnapshot 不参与同步**（各端自行拉取，避免同步流变大、密钥误入）。

### 7.2 同步总原则：每台设备只写"自己的文件"

合并 = 按 UUID 做幂等并集，**从设计上排除冲突**，不需要复杂的 CRDT。这决定了下面两种传输都能做得极简。

### 7.3 传输方式 ①：局域网直连（默认，¥0）

```
发现：UDP 广播（固定端口 + 协议魔数 + 版本 + 设备 ID）→ 对端单播应答（含 TCP 端口）
配对：首次两端各显示 6 位配对码 → PIN + PBKDF2 派生密钥 + 指纹确认 → 存储密钥
同步：TCP 直连，AES-256-GCM 加密；交换游标 → 按游标增量互推事件 → ACK 更新游标
```

- 同一家庭 Wi-Fi 下**自动**同步；出差/断网不影响本地记录，回来自动补齐。
- 支持多设备（多台 PC + 多部手机）两两互同步，无需中心节点。

### 7.4 传输方式 ②：WebDAV（可选，¥0 —— 解决"不在同一 Wi-Fi"）

- 前提：用户有自己的任意 WebDAV（**坚果云免费版**约 1GB/月上传流量，纯文本日志每月仅几 KB 绰绰有余；或自建 Nextcloud 等）。
- 布局：`TimeRail/sync/<device_id>/2026-01.jsonl.enc` + `TimeRail/state/<device_id>.json`。
- **只写自己的月度文件**、只读别人的 → 冲突不可能发生；文件先 AES-GCM 加密再上传，服务商也看不到内容。
- 附带收益：这天然就是一份**异地备份**；换手机/重装 = 重新配对即可，数据不丢。
- UI 上做成"可选高级功能"，主推局域网直连，避免吓退小白用户。

### 7.5 成本核算（全部为零）

| 项目 | 费用 |
|------|------|
| Steam Web API key（官方免费申请） | ¥0 |
| 局域网直连同步 | ¥0 |
| WebDAV（坚果云免费额度） | ¥0 |
| GitHub 仓库 / Actions / Releases | ¥0 |
| 自建服务器（可选，进阶用户自己的旧电脑/NAS） | ¥0 |

### 7.6 协议工程质量保障

- schema 带版本号，向后兼容策略写入文档；
- `core/` 放协议规范 + **跨端共用的黄金测试向量**（同一组事件文件，两端合并结果必须一致）；
- 设备时钟偏差处理：事件只带各自设备的 UTC 时间，合并不依赖跨设备时钟相等；做偏差校正提示。

---

## 8. 里程碑与验收标准

> 工期为业余时间投入的粗估，仅供参考；M1→M2 与 M3 可以并行（不同代码库）。
>
> **进度（2026-12-26）**：M0/M1 ✅；M2 中 Steam 官方时长接入、手动添加游戏、分类/收藏系统已完成，游戏安装自动发现待做；M4 WebDAV 同步 ✅（单文件全量加密包布局，含文件导出/导入）；M3 / M5 / M6 未开始。

| 里程碑 | 内容 | 验收标准 | 粗估 |
|--------|------|----------|------|
| **M0 仓库奠基** | 仓库结构、MIT LICENSE、CI 骨架、双语 README 骨架、issue 模板 | CI 绿灯 | 0.5 天 |
| **M1 Windows MVP** | 前台采集、空闲切分、SQLite、托盘常驻、日/周统计、开机自启 | 连续运行 48h 内存稳定；重启后数据完整 | 1–2 周 |
| **M2 游戏发现 + Steam 时长接入** | Steam/Epic/GOG 发现、通用安装检测、归类确认流、封面图；手动添加 exe/目录规则、编辑（改名/分类/别名）、库内搜索、**自定义分类（自建类名/多选归属/按分类统计）**；**Steam Web API 官方时长（key 配置、加密存储、6h 缓存刷新）** | 装一个 Steam 游戏 + 一个独立 exe 游戏均自动入库并计时；手动添加一个未识别的 exe 游戏并改名后，运行即正确计时；新建分类并归入两个游戏后，按分类统计正确；App 显示的 Steam 总时长与 Steam 客户端一致（取整差异内） | ~1.5 周 |
| **M3 Android MVP** | UsageStats 采集、权限引导、游戏标注、国产 ROM 引导页 | 与系统"数字健康"对比误差 < 5% | 1–2 周 |
| **M4 WebDAV 同步**（评审 P1-1 先做：无发现无监听，工作量小） | WebDAV 适配器（AES-GCM 加密、月度文件布局）、CSV/JSON 导入导出 | 两台设备经坚果云同步成功且文件已加密 | ~1 周 |
| **M5 局域网直连**（评审 P0-3：Android 只发起不监听；手动填 IP 兜底） | UDP 发现（Android 需 MulticastLock）、配对加密、增量同步 | 同 Wi-Fi 下手机 15 分钟内完成同步；模拟 AP 隔离时手动填 IP 仍可同步 | ~1 周 |
| **M5b GOG Galaxy 读取**（可选件；评审 P2：独立封装、失败静默降级） | 只读 `galaxy-2.0.db`（多平台聚合时长） | Galaxy 数据能读出并显示 | ~0.5 周 |
| **M6 发布打磨** | 图表/热力图、L1+L2 合并展示完善、双语文档、Release（安装包 + APK） | GitHub Releases 提供 exe 与 apk；有使用截图/GIF | ~1 周 |
| v1.x | 跨设备同一游戏自动合并；Windows SRUM 历史使用恢复调研（实验性）；若 Epic 推官方接口再评估 | 按社区反馈排期 | — |
| v2 | Xbox / PSN 接入调研 | — | — |

---

## 9. 风险与对策

| 风险 | 影响 | 对策 |
|------|------|------|
| Steam API key 泄露 | 他人可读账号游戏数据 | DPAPI/Keystore 加密存储、不进同步流、文档说明、一键清除 |
| Epic 无公开文档接口 | 读不到官方时长 | 已决定不接入，时长由自测覆盖；仅保留游戏发现（manifest 监听），无接口依赖 |
| GOG Galaxy 数据库被锁 / 结构变更 | 读不出数据 | 复制后读；读取层做容错，失败只影响可选项 |
| 提权游戏读不到进程路径 | 计时归不到具体游戏 | 标题匹配兜底 + 可选管理员模式 + 文档说明 |
| 启动器套壳 / 父子进程割裂 | 计时挂在 launcher 上或漏计本体 | 手动规则支持目录匹配与"父子进程关联"开关；自动发现同样应用该逻辑 |
| Steam 公共接口限流/不可用 | 拿不到"是否游戏"元数据 | manifest 本地名兜底；缓存 + 退避；封面走静态 CDN |
| UWP/Game Pass 窗口特殊 | 商店游戏识别不了 | ApplicationFrameHost 解析，排在 M2+ |
| 反作弊游戏限制进程枚举 | 个别游戏计时异常 | 我们只读前台窗口句柄，不注入不挂钩，风险低；收集 issue 逐个适配 |
| 国产 ROM 杀后台 | 安卓同步不及时 | 白名单引导页 + WorkManager 重试 |
| 设备时钟偏差 | 展示层时间略偏 | 按设备显示 + 偏差检测提示 |
| 用户隐私顾虑 | 不敢授权"使用情况访问权" | 默认全本地、开源可审计、同步端到端加密、文档讲清楚 |
| 蒸汽平台（Steam China）路径差异 | 检测不到 | 库路径同时读注册表 + 配置项手动添加 |

---

## 10. 开源运营

- **License**：推荐 **MIT**（对个人工具类项目传播最友好）；若希望衍生项目必须开源则选 GPL-3.0。
- **README**：中文为主 + 英文版（`README.zh-CN.md` / `README.md`），首屏放 GIF 演示。
- **工程规范**：Conventional Commits、`main` + PR 流程、CHANGELOG 自动生成、issue/PR 模板、GitHub Actions 双端 CI 与自动 Release。
- **分发**：Windows 走 GitHub Releases（后期可加 winget/scoop）；Android 直接发 APK（后期可上 F-Droid）。
- **社区**：GitHub Discussions 收集游戏识别需求（"帮我适配 XX 平台"）——这是天然的迭代来源。
- **命名（已定，2026-12-26）**：**TimeRail（时轨）**，仓库 `time-rail`。查重结论：同名仅一个异领域 IntelliJ 插件（3 星）；备选 HourLog（命名空间干净）；PlayLog 有同概念小项目且近音知名项目 Playnite，不选；playcount（中文社区负面联想）、gametrack（被 SteamTracking 系列霸占搜索）、chronoplay（45 星学术项目占位）均不推荐。

---

## 11. 待确认事项（动手前需用户拍板）

1. ~~项目名与仓库名~~ **已定**：TimeRail（时轨），仓库 `time-rail`，命名空间 `TimeRail`。
2. Windows 技术栈接受 C#/.NET 吗？（本文按 C# 规划；换 Rust+Tauri 工期 +30% 左右）
3. GOG Galaxy 读取（M5 可选件）是否保留？（Epic 官方数据已确定不接入）
4. 同步里"跨设备同一游戏合并展示"是 v1 就要，还是可以放到 v1.x？（本文按可后置规划）
