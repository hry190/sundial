# 时轨 Sundial

本地优先的开源游戏/应用时长记录工具。Windows 端自动记录每个程序的使用时长，界面与交互向 Steam 学习；支持读取 Steam 官方时长、自定义分类与收藏、多电脑合并记录。计划支持 Android 端（尚未开始）。

> 状态：**Windows 端持续迭代中**（Android 端未开始）。完整产品计划与路线图见 [docs/PLAN.md](docs/PLAN.md)，外部评审约束见 [docs/PLAN-REVIEW.md](docs/PLAN-REVIEW.md)。

## 功能

**时长记录**
- [x] 前台应用时长：1 秒轮询、空闲切分（默认 5 分钟，设置页可调 3/5/10/15）、休眠/恢复与时钟跳变兜底、跨零点会话切分、崩溃最多丢 10 秒数据
- [x] 不记录自身与系统组件（资源管理器、截图工具、搜索/开始菜单宿主、输入法宿主、UWP 宿主、Windows 设置等），也不记录完全无法识别的无标题窗口
- [x] `steamwebhelper.exe` 等子进程自动归并到宿主应用（Steam 只出现一条）

**Steam 集成**
- [x] 读取 Steam 官方时长（Web API，免费 Key）：支持多个 Steam 账户、可选网络代理；详情页总时长标注“（Steam 官方）”
- [x] Steam 官方封面（详情页大图 `library_hero`）+ 本地游戏图标（侧栏 32×32，免联网）
- [x] “开始”按钮启动 Steam 游戏（`steam://rungameid` 协议）；“最后运行日期”今天启动过显示“今天”

**界面（学 Steam）**
- [x] 单窗口库布局：左侧应用栏（搜索 / 分类筛选 / ★ 收藏 / 列表）+ 右侧详情区（Steam 主页式排版：封面横幅 + 开始按钮 / 最后运行日期 / 总时长 + ⚙ 设置 / ℹ 信息 / ♥ 收藏）
- [x] 左侧列表右键菜单：开始、添加至收藏夹、添加至 ›（自定义分类勾选）、管理 ›（打开安装目录 / 重命名 / 更换封面 / 清除封面 / 移除游戏）、属性…
- [x] 自定义分类：自建分类与类名、多选归属、按分类筛选、右键重命名/删除；收藏与“移除游戏”（可恢复的隐藏）
- [x] 自定义封面图片；设置窗口（常规 / 计时 / 数据 / Steam / 同步）；深色标题栏与胶囊滚动条

**多电脑同步（零成本）**
- [x] 手动方式：**导出 / 导入记录文件**（最简单，详见下文）
- [x] 自动方式：**WebDAV 同步**（可选进阶，端到端加密，详见下文）
- [x] 手动添加游戏（侧栏左下角“＋ 添加游戏”：选 exe 登记，运行后开始计时）

**待完成**
- [ ] 游戏安装自动发现（Steam/Epic 库监听、独立 exe 归类提示）
- [ ] Android 端；局域网直连同步；GOG Galaxy 读取；正式发布打包

## 多电脑同步

同一款游戏在两台电脑上的时长会自动合并（会话按 UUID 去重、按 exe 路径对齐条目、时长相加；Steam 官方时长本身是账号级，天然一致）。

### 方式一：导出 / 导入记录文件（推荐，最简单）

1. 电脑 A：⚙ 设置 → 数据 → **导出记录…**，生成 `Sundial_<机器名>_<时间>.timerail.json`；
2. 把文件传给电脑 B（U 盘 / 微信文件传输 / 网盘同步文件夹均可）；
3. 电脑 B：⚙ 设置 → 数据 → **导入记录…**，选择该文件，提示“新增 N 条会话”即合并完成；
4. 反向再做一次（B 导出 → A 导入），两端数据即对齐。

重复导入是安全的：会话以 UUID 幂等去重（`INSERT OR IGNORE`），分类按名称对齐，不会重复计时。导出文件是明文 JSON，请只在自己设备间传。

### 方式二：WebDAV 自动同步（可选进阶）

适合想让两台电脑自动合并、不想每次手动导文件的用户。**需要自备一个 WebDAV**：

- 推荐**坚果云免费版**：WebDAV 地址 `https://dav.jianguoyun.com/dav`，在“账户信息 → 安全选项 → 添加应用密码”生成专用密码（不要用登录密码）。免费额度对纯文本记录绰绰有余；
- 也可以用任何 WebDAV（Nextcloud、自建等）。

**配置步骤（每台电脑各做一次）**

1. 打开时轨 → ⚙ 设置 → **同步** 页；
2. 填写：WebDAV 地址、账号、应用密码、**同步密码**（自己定一串口令，**所有电脑必须完全一致**，数据用它加密和解密）；
3. 勾选“**启动时自动同步 + 每 30 分钟**”，点“**保存并立即同步**”；
4. 成功提示“同步完成：已上传本机 N 条会话；从 X 台设备合并新增 M 条”。

**工作原理与安全**

- 每台电脑只写自己的文件 `TimeRail/sync/<设备ID>.timerail.enc`（只写己方文件，天然无冲突），再拉取其他设备的文件合并；
- 数据 **gzip + AES-GCM 端到端加密**后上传（密钥由同步密码经 PBKDF2 派生），WebDAV 服务商看不到明文；
- 应用密码与同步密码用 Windows DPAPI 加密只存本机；不配置就不会有任何联网行为；
- 同步走幂等合并，重复执行安全；忘记同步密码需所有设备一起更换（不同步密码的设备无法互相解密，会明确报错）。

> 不用 WebDAV 的话，完全忽略“同步”页即可，不影响任何本地功能。

## 隐私

- 记录数据只保存在本机 `%APPDATA%\TimeRail\`（SQLite），无遥测；
- 只记录“哪个程序、何时开始、何时结束”，不采集窗口内容，不截屏；
- 联网仅发生在用户主动配置的功能上：Steam 官方时长/封面拉取、WebDAV 同步（若配置）。

## 构建与运行

需要 [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)（Windows 10/11）：

```powershell
dotnet build windows/TimeRail/TimeRail.csproj -c Release
dotnet run --project windows/TimeRail/TimeRail.csproj
```

运行后程序在系统托盘常驻，双击托盘图标打开仪表盘；退出请用托盘右键菜单。

### 打包便携单文件版（拷到别的电脑直接运行）

```powershell
dotnet publish windows/TimeRail/TimeRail.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o dist
```

生成的 `dist\Sundial.exe` 是自包含单文件（约 73 MB，已内置 .NET 运行时）：目标电脑 **无需安装 .NET 或任何依赖**，拷过去双击即用。数据仍然各自保存在本机 `%APPDATA%\TimeRail\`，多台电脑间可用上文“多电脑同步”的方式合并。

## License

[MIT](LICENSE)
