# 时轨 TimeRail

本地优先的开源游戏/应用时长记录工具（开发中）。Windows + Android 双端自动记录每个程序的使用时长，主动发现新游戏，可读取 Steam 官方时长数据，双端数据零成本同步。

> 状态：**M1 开发中**（Windows 端 MVP）。完整产品计划与路线图见 [docs/PLAN.md](docs/PLAN.md)。

## 功能进度

- [x] Windows 前台应用时长记录：1 秒轮询、空闲切分（默认 5 分钟）、休眠/恢复处理、跨零点会话切分
- [x] 托盘常驻 + 统计仪表盘（今天 / 近 7 天 / 近 30 天 / 全部）
- [x] 自定义分类系统（学 Steam 收藏夹）：侧栏"＋ 新建分类"、类名自己起、一个应用可归入多个分类、点分类筛选列表、右键重命名/删除；详情页用多选标签归类
- [x] Steam 式收藏与管理/设置：详情页星标收藏 + 侧栏"★ 收藏"筛选；⚙ 管理菜单（打开安装目录、清除自定义封面、加/取消收藏）；Steam 式设置窗口（常规/计时/数据，空闲阈值可调、打开数据文件夹）
- [x] Steam 风格界面（配色取自本机 Steam 客户端样式源）：单窗口库布局——左侧应用栏（搜索 + 封面缩略图 + 时长 + 分类筛选）+ 右侧详情区（Hero 头图、总/今天/过去两周时长、按天游玩记录），支持上传自定义封面图片、改名、别名
- [x] 开机自启（可选）、单实例保护、崩溃最多丢 10 秒数据
- [ ] 游戏自动发现（Steam / Epic / GOG / 独立 exe）与 Steam 官方时长接入（M2）
- [ ] Android 端（M3）、局域网同步（M4）、WebDAV 同步与 GOG Galaxy 读取（M5）

## 隐私

- 所有数据只保存在本机 `%APPDATA%\TimeRail\`（SQLite），不联网、不遥测。
- 只记录"哪个程序、何时开始、何时结束"，不采集窗口内容，不截屏。

## 构建与运行

需要 [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)（Windows 10/11）：

```powershell
dotnet build windows/TimeRail/TimeRail.csproj -c Release
dotnet run --project windows/TimeRail/TimeRail.csproj
```

运行后程序在系统托盘常驻，双击托盘图标打开仪表盘；退出请用托盘右键菜单。

## License

[MIT](LICENSE)
