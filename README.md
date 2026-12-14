# DevClean

**DevClean is a Windows disk cleanup tool for developers that scans allowlisted system and developer tool caches, reports their size and risk, and lets users select what to clean.**

**项目介绍 / Project website:** [简体中文](https://suboy1219.github.io/suboy/tools/dev-clean/) · [English](https://suboy1219.github.io/suboy/en/tools/dev-clean/)


[English](README.en.md) | 简体中文

当前版本 **v1.1.0** · [更新日志](CHANGELOG.md)

面向开发者的 Windows C 盘清理工具。扫描系统和开发工具链的缓存目录，按大小与风险列出，
勾选后清理。只处理内置白名单，不触碰个人文档与代码。

> 本文截图由内置演示模式（`DevClean.exe --demo`）生成，使用虚构的磁盘容量与缓存数据，
> 不包含用户名、真实可用空间或本机缓存信息。

## 直接运行

从 [GitHub Releases](https://github.com/suboy1219/DevClean/releases/latest) 下载 `DevClean.exe`，双击运行（Windows x64）。

免安装单文件版本：

```
publish\DevClean.exe
```

双击即可运行，不需要安装 .NET。首次启动会自动扫描，通常 15-30 秒。
正常打开界面时会自动请求管理员权限；如果取消 UAC，程序仍会以普通权限打开，
之后可以在界面顶部点击“以管理员身份重启”。

只想先看界面效果，可以用演示模式，不会读取或删除任何本机文件：

```powershell
.\publish\DevClean.exe --demo
```

## 效果图

### 主界面

![主界面](docs/screenshot.png)

### 开发工具缓存

![开发工具缓存](docs/screenshot-dev.png)

### 清理确认

![确认清理](docs/confirm.png)

## 功能

- 扫描 C 盘可清理项，显示实际占用大小、风险等级和是否需要管理员权限
- 按 `Windows 系统` / `开发工具缓存` / `浏览器与常用应用` / `其他与排查` 分组
- 扫描完成后自动勾选“安全”级别的建议清理项，可手动取消
- 风险分级：安全 / 谨慎 / 高风险；高风险项默认不勾选，确认弹窗里还需额外确认
- 启动时自动请求管理员权限，取消后仍可普通权限运行并随时重试
- 最小化时隐藏到系统托盘，双击托盘图标恢复，右键菜单可打开或退出
- 清理后显示逐项结果、失败原因和累计释放空间
- 程序运行期间每天 23:00 自动清理用户临时文件（`%TEMP%`），关闭程序后不再执行
- 日志写入 `%LOCALAPPDATA%\DevClean\logs`
- 提供命令行模式，便于自动化、CI 和验证
- 帮助菜单提供使用说明、GitHub 项目主页和检测更新；发现新版后前往发布页下载

## 覆盖范围（部分）

**Windows 系统**

用户/系统临时文件、Windows 更新下载缓存、传递优化、错误报告、崩溃转储、Prefetch、
Windows 日志、Windows.old、升级残留、回收站、缩略图、WinSxS、休眠文件。

**开发工具**

npm / Yarn / pnpm / pip / NuGet / Gradle / Maven / Cargo / rustup / Go /
Dart Pub / JetBrains / VS Code / Visual Studio / ASP.NET 临时文件 / Electron /
Docker prune / Unity / Unreal / Android 模拟器快照 / ccache。

**浏览器与常用应用**

Chrome / Edge / Brave / Firefox / WebView2 / Office / Microsoft Store / NVIDIA。

另支持 VS Code / Cursor 扩展安装包缓存、Cursor 缓存、DevEco Studio 缓存与索引。
豆包及部分 Electron 应用仅处理明确列出的网页缓存目录，建议退出对应应用后清理。
Codex 运行时、编辑器已安装扩展、WPS 组件、移动应用引擎及 Office 文档缓存仅统计，
不会纳入可清理总量或自动清理。休眠文件会显示实际大小，但关闭休眠仍属于高风险操作。

> 虚拟内存文件（pagefile.sys）和下载文件夹只统计大小，不会自动删除。
> Docker 只有在检测到 `docker.exe` 时才会显示，执行的是 `docker system prune`，
> 不会直接删除 WSL 虚拟磁盘。

## 安全设计

- 每个清理项都是固定白名单路径，不做“扫描整个用户目录再删除”的模糊操作
- 拒绝磁盘根目录、Windows、Program Files、用户主目录、AppData 根、桌面、文档、下载等目标
- 递归删除时不跟随 junction / 符号链接，只删除链接本身
- 只读文件先清除只读位，正在被占用的文件跳过并统计，不强行结束进程
- 删除前展示完整路径、大小和风险等级，高风险项需要二次确认
- 每次清理写入本地日志，可追溯清理了哪些目录

## 构建

需要 .NET 10 SDK（含 Windows Desktop 运行时）。

```powershell
dotnet build -c Release
dotnet run -c Release
```

发布为免安装单文件 exe（自包含运行时，约 60 MB）：

```powershell
.\build.ps1 -SelfContained
```

目标机器已安装 .NET 10 Desktop Runtime 时，可发布更小的依赖版：

```powershell
.\build.ps1
```

## 目录迁移到 D 盘

主界面右上角点击 **迁移到 D 盘**，查看支持的目录、大小、目标和状态。
目前支持 VS Code / Cursor 已安装扩展、Android AVD 数据、NuGet 全局包、npm / pip 缓存、
DevEco Studio 本地数据。仅迁移固定白名单中的用户目录，不移动 Windows、Program Files、
个人文档或正在使用的 Codex 运行组件。

1. 关闭对应工具，选择目录并点击 **迁移到 D 盘**。目标为 `D:\DevCleanData\<用户名>\<条目>`。
2. 程序复制文件、时间和访问权限，并用 SHA-256 校验文件及附加数据流。
   切换成功后原路径通过目录联接继续访问 D 盘；此时 C 盘原备份仍保留，尚未释放空间。
3. 检查对应工具正常后，关闭工具并点击 **释放原备份**，验证后删除 C 盘原备份。
4. 需要撤销时点击 **恢复 / 撤销**，以 D 盘当前数据恢复原目录。恢复可能需要 C 盘有足够空间，
   完成后 D 盘副本保留供核对，不自动删除。

D 盘必须是本地 NTFS 磁盘，迁移后需保持可用且盘符不变。目标已有数据时不会合并或覆盖；
目录含链接、加密或离线文件时会停止迁移。发生中断后，原目录、备份及迁移记录会保留，
可以重新打开迁移窗口恢复或撤销。迁移期间清理与定时清理暂停，后续 C 盘清理扫描不会跟随迁移链接，
也不会处理迁移原备份或恢复副本。

## 命令行

```powershell
DevClean.exe                     # 图形界面
DevClean.exe --demo              # 演示模式，使用示例数据
DevClean.exe --scan              # 扫描并输出报告
DevClean.exe --scan --json       # JSON 输出
DevClean.exe --scan --out report.txt
DevClean.exe --clean-safe --yes  # 自动清理“安全”级项目，会真实删除
DevClean.exe --selftest          # 删除逻辑自检
DevClean.exe --migration-list    # 只读列出迁移目录、状态与预计大小
DevClean.exe --migration-selftest # 在独立临时测试目录验证迁移、校验与恢复
DevClean.exe --help
```

## 已知限制

- v1.0 界面为中文，英文界面在后续版本中补充
- 程序未做代码签名，首次运行可能出现 SmartScreen 提示
- 浏览器、IDE、Docker 等程序运行时，部分文件会被占用并自动跳过
- Windows Update、WinSxS、Windows.old、休眠文件等需要管理员权限
- 暂不包含注册表清理、启动项管理、驱动清理

## 后续方向

进程占用检测与一键关闭提示、WSL / Docker 虚拟磁盘压缩、大文件排查、
定时扫描提醒、英文界面与安装包。

## 目录结构

```
Models/            清理项与枚举模型
Services/          清单、演示数据、路径解析、大小扫描、清理器、提权、命令行
ViewModels/        主界面视图模型
Views/             清理确认弹窗
Themes/            界面样式
MainWindow.xaml    主界面
docs/              README 截图（演示数据）
```

## 检测更新

在窗口中选择 **帮助 → 检测更新**。程序会比较当前版本和本项目 GitHub 最新正式发布版；发现新版后可选择打开发布页下载。无正式发布版或网络失败时会显示提示。帮助菜单中的 **GitHub 项目主页** 可直接打开源码仓库。
