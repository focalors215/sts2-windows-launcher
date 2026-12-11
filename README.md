# 杀戮尖塔 2 启动器（Windows / macOS）

一个原生的 Windows 和 macOS 启动器，用来管理《杀戮尖塔 2》电脑版的多个版本、启动配置和 MOD。功能参照安卓启动器 [Sts2MobileLauncher](https://github.com/ModinMobileSTS/Sts2MobileLauncher)，代码是用 C# 重新编写的，不包含任何游戏文件。

> 非官方项目，与 Mega Crit 无关。你需要自己拥有正版游戏。

## 下载

到 [Releases](https://github.com/focalors215/sts2-windows-launcher/releases) 下载最新的 `Sts2Launcher-*-win-x64.zip`，解压后运行 `Sts2Launcher.exe`。自带 .NET 运行库，不需要另外安装。

macOS 版从 v0.6.0 之后的版本起也放在 Releases 里，下载和安装方法见 [macOS 版](#macos-版)。

## 当前功能

Windows 版和 macOS 版功能相同。下面的路径和说法以 Windows 为例，macOS 上的不同之处见 [macOS 版](#macos-版)。

- **界面**：深色主题，左侧导航。第一次打开时有新手引导（找游戏、存档和 MOD 的注意事项、联机名字），之后可以在首页重新打开。
- **首页**：当前配置的游戏版本、启用 / 已装 MOD 数、本地存档栏位和占用空间、存档快照数，一键启动，以及常用操作的快捷入口。
- **游戏版本**：自动查找 Steam 版；添加已有的游戏文件夹；把电脑版游戏压缩包导入为独立副本，多个版本可以并存。会识别并拒绝安卓专用的游戏包。
- **启动配置**：每个配置选择一个游戏版本、一组 MOD 和加载顺序、启动参数。可以新建、复制、重命名、删除。
- **独立存档**：配置里勾选“独立存档”后，这个配置有自己的一套存档、进度和游戏设置。启动时启动器把它的存档换进游戏的存档文件夹（`%APPDATA%\SlayTheSpire2\default\1`），其他配置的存档放在旁边的 `sts2launcher-profiles\` 里。第一次使用是新存档，沿用当前的游戏设置。快照、Steam 云存档和 WebDAV 都跟着当前配置的存档走；独立存档在 WebDAV 上用单独的文件夹（同步名称后加配置编号），不会和共用存档混在一起。
- **MOD 库**：从压缩包、文件夹或单个文件导入；同名 MOD 可选择替换；显示版本、作者和前置 MOD。
- **启动前检查**：缺少前置、前置未启用、前置顺序靠后、游戏版本过低、与手动安装的 MOD 冲突、清单声明了 DLL / PCK 但文件不存在。“一键修复”会自动启用 MOD 库里已有的前置、把前置排到前面、移除已删除的 MOD。
- **启动**：把配置里的 MOD 放进游戏的 `mods\_sts2launcher\`（每次启动重建，手动放进 `mods` 的 MOD 不受影响），在游戏的 `settings.save` 里打开 MOD 并设定顺序（修改前备份为 `settings.save.sts2launcher.bak`），然后直接启动游戏的 exe，固定带上 `--force-steam off`，不需要打开或登录 Steam 客户端（离线存档在 `%APPDATA%\SlayTheSpire2\default\1`）。可以选择渲染方式（默认 `--rendering-driver vulkan`），启动页会显示完整的命令行预览。
- **Steam 登录**：账号密码（支持邮箱验证码、手机令牌验证码和手机确认）或手机扫码登录，不需要打开 Steam 客户端。登录凭据用 Windows 账户（DPAPI）加密保存在本机，密码不保存。
- **下载游戏**：列出游戏的各个分支，下载正式版、测试版，或按清单 ID 下载旧版本，放进启动器的数据目录，与 Steam 客户端那份互不影响。下载可断点续传，每个文件下载后都会校验。
- **云存档**：比较离线存档文件夹和 Steam 云端存档；下载或上传有改动的存档。两边都改过时会先询问；下载前本地存档会先打包备份。只同步游戏自己的存档文件（`settings.save` 可选）。
- **创意工坊**：可以输入物品 ID 或页面链接直接查找。登录 Steam 后搜索、按热门/订阅数/评分/时间排序浏览、查看我的订阅；订阅或取消订阅；把物品下载安装进 MOD 库（可一次安装全部订阅）；检查已安装物品的更新（不登录也能检查）。
- **尖塔补给站**（默认关闭）：在“创意工坊”页勾选“用尖塔补给站下载”后，不登录 Steam、账号没买游戏也能下载公开的创意工坊 MOD。这是 apricityx 维护的第三方服务，和安卓启动器用的是同一个：启动器从站点拿到下载信息和临时授权，再从 Steam CDN 下载并按清单校验每个文件，不会向站点提供任何 Steam 账号信息。服务可用性和内容由第三方决定，开启前请阅读页面上的“关于尖塔补给站”。
- **NexusMods**：无需密钥即可搜索和浏览（可按 MOD 页面地址或编号直接打开），查看每个 MOD 的文件列表。填写个人 API 密钥后：高级会员可直接下载；普通会员在网页上点“Mod Manager Download”，启动器接收 nxm 链接后自动下载（可设为 nxm 链接处理程序，或手动粘贴链接）。可检查已安装 MOD 的更新。
- **存档快照**：一键备份整个离线存档文件夹，可随时恢复；下载云存档 / WebDAV 存档前、恢复快照前自动拍快照；可设置保留数量。恢复前先校验快照完整性（路径、文件数、CRC）。格式与安卓版相同。
- **导入 / 导出存档 ZIP**：把整个存档文件夹导出成一个 ZIP，或导入本启动器、安卓启动器导出的 ZIP（导入前自动拍快照）。不用 WebDAV 也能在手机和电脑之间搬存档。
- **一般存档和 MOD 存档**：游戏只要加载了任何 MOD，就会改用另一套存档（`modded` 文件夹）。启动器在“存档”页显示两套存档的栏位数，可以双向复制（复制前拍快照）；第一次用启用了 MOD 的配置启动、而 MOD 存档还是空的时，会提示你把进度复制过去。
- **WebDAV 存档同步**：坚果云、Nextcloud、群晖等。远端目录和清单格式与安卓版一致，手机和电脑填同一个“同步名称”即可互相同步。模式：关闭 / 手动 / 启动前自动下载 / 全自动（启动前下载、退出游戏后上传）。密码用 DPAPI 加密保存，不跟随重定向。
- **日志**：列出游戏数据目录、游戏目录和启动器的日志，可筛选、只看错误和警告。
- **AI 日志分析**：填写任意 OpenAI 兼容服务（DeepSeek、OpenAI、本机 Ollama 等）后，AI 只能通过“列出 / 搜索 / 读取日志”三个只读工具分析崩溃原因，并按“文件:行号”引证。密钥加密保存在本机。
- **压缩包格式**：MOD 导入支持 zip、7z、rar。MOD 列表会显示每个 MOD 的来源。
- **局域网联机 MOD**（启动器自带，首次运行时放进 MOD 库，来源显示“启动器自带”；删掉后不会自动装回）。在启动配置里勾选“局域网联机（启动器）”即可：
  - 房主照常在游戏里“开房”，之后会弹窗列出本机的局域网地址（端口 33771）。房主自己不装这个 MOD 也能开房，只是不显示地址。
  - 加入的人打开“加入”页面，输入房主的 IP 和端口（也可以写成 `IP:端口`），按回车或“加入”。上次的地址会记住。
  - 每台电脑会生成一个固定的随机玩家编号，多个玩家可以同时加入，读取联机存档时身份保持一致。联机冒险结束后，加入的一方也会正常更新解锁进度。
  - 联机双方的游戏版本和“影响玩法”的 MOD 要一致（游戏自己会检查）；这个 MOD 不影响玩法，所以不要求对方也装。
  - 第一次开房时 Windows 防火墙可能弹窗，请允许“专用网络”（macOS 询问时点“允许”）。不在同一局域网时可以用 Tailscale、ZeroTier 等虚拟局域网。
  - “联机”页可以设置玩家名称（游戏里自己显示这个名称，别人显示为“玩家 xxxx”；名称同时决定联机编号，和安卓启动器的“自定义玩家 ID”算法相同，同名就是同一个玩家），以及“兼容 MOD 名单”（对方装了只能在他那边运行的 MOD 时，把名称填进来以通过游戏的 MOD 一致性检查）。
- **全部解锁**：在“存档”页点“全部解锁…”，下次用当前配置启动时，启动器自带的“启动器工具”MOD 会执行游戏自带的开发者命令 `unlock all`（角色、卡牌、遗物、药水、事件、怪物、纪元、进阶）。只作用于当前配置的存档，解锁前自动拍快照，进行中的冒险不受影响。
- **快速重开**：在启动配置里勾选“启动器工具”MOD 后，单人游戏的暂停菜单多一个“重打”按钮：直接读取自动存档，重打当前房间，不用先退回主菜单。装了 quickRestart2 MOD 时不重复添加。
- **超过 4 人联机**（实验功能）：启动器自带的“超过 4 人联机（启动器）”MOD 把房间上限提高到 5～16 人（在“联机”页设置，默认 8，只看房主的设置），并为第 5 个及以后的玩家补上营火座位和宝箱房的遗物位。
  - 它改变了联机数据的格式，**所有玩家都要启用**（游戏会检查，缺的人进不来）。和手机版、RMP 等其他解除人数限制的 MOD 不通用，也不要同时启用。
  - 房主只勾这个就能开房；加入的人还要勾选“局域网联机（启动器）”。
  - 和启用任何 MOD 一样，游戏会改用 MOD 存档。超过 8 人时界面会很挤。

- **检查更新**：启动时检查 GitHub 上有没有新版本（可在“关于”页关闭或手动检查），有新版本时首页会提示，点“下载新版本”打开发布页。

快速重开和超过 4 人联机还没有在真实游戏里实际玩过（只验证过补丁能打到游戏代码上、16 人的联机数据能正确收发），遇到问题欢迎反馈。

## macOS 版

> macOS 版目前只用模拟的游戏目录测试过，还没有在真实的 Mac 和游戏上验证。

安装包在 [Releases](https://github.com/focalors215/sts2-windows-launcher/releases) 里（名字带 `macos` 的压缩包，v0.6.0 之后的版本才有）；最新的开发版在 GitHub Actions 的构建产物（Artifacts）里，也可以按“构建”一节自己生成。

需要 macOS 12 或更新版本。Apple 芯片（M 系列）用文件名里带 `arm64` 的压缩包，Intel Mac 用带 `x64` 的。

### 安装和第一次打开

1. 解压，把“杀戮尖塔2启动器.app”拖进“应用程序”文件夹。
2. 启动器没有苹果开发者签名，第一次打开可能被系统拦下：打开“系统设置 → 隐私与安全性”，在页面下方点“仍要打开”（macOS 14 及更早版本：按住 Control 点图标，选“打开”）。
3. 如果提示“已损坏”，在“终端”里运行一次：

   ```bash
   xattr -cr "/Applications/杀戮尖塔2启动器.app"
   ```

4. 第一次启动游戏时，macOS 可能不允许启动器往游戏里放 MOD：打开“系统设置 → 隐私与安全性 → App 管理”，打开本启动器的开关，然后重新打开启动器。
5. 保存密码或密钥时，系统可能询问是否允许访问钥匙串，请选“始终允许”。

### 和 Windows 版的不同

| | macOS |
|---|---|
| Steam 版游戏位置 | `~/Library/Application Support/Steam/steamapps/common/Slay the Spire 2/SlayTheSpire2.app` |
| “添加文件夹” | 选择装着 `SlayTheSpire2.app` 的那个文件夹 |
| MOD 放置位置 | `SlayTheSpire2.app/Contents/MacOS/mods/_sts2launcher/` |
| 离线存档 | `~/Library/Application Support/SlayTheSpire2/default/1` |
| 联机设置文件 | `~/Library/Application Support/SlayTheSpire2/sts2launcher_lan.json` |
| 渲染方式 | 默认不指定；Intel Mac 黑屏时试 OpenGL |
| 密码和密钥 | 加密保存在本机，加密用的钥匙存在 macOS 钥匙串 |
| 下载游戏、导入压缩包 | 只接受 macOS 版游戏 |

局域网联机时，如果系统询问是否允许游戏接收传入连接，请点“允许”。

## 数据存放位置

- 启动器数据：`%LOCALAPPDATA%\Sts2Launcher\`（配置 `launcher.json`、MOD 库 `mods\`、导入和下载的游戏 `games\`、Steam 登录凭据和云存档备份 `steam\`）。
  macOS 上是 `~/Library/Application Support/Sts2Launcher/`。
- 便携模式：在 `Sts2Launcher.exe`（macOS：启动器的 `.app`）旁边放一个空的 `portable.txt`，数据会放在旁边的 `data` 文件夹里。

## 构建

需要 [.NET 10 SDK](https://dotnet.microsoft.com/download)。

```powershell
dotnet build Sts2Launcher.slnx
dotnet test tests/Sts2Launcher.Core.Tests
dotnet run --project src/Sts2Launcher.App
```

生成单文件 exe：

```powershell
dotnet publish src/Sts2Launcher.App -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o publish
```

生成 macOS 应用（在 Mac 或 Linux 上运行，结果在 `publish/`；`arm64` 是 Apple 芯片，`x64` 是 Intel）：

```bash
mac/build-app.sh arm64
```

推送到 GitHub 后，Actions 会自动构建和测试，并上传 Windows 的 `Sts2Launcher.exe` 和 macOS 的两个 zip。推送 `v*` 标签（例如 `v0.5.0`）会自动发布 Release（目前只含 Windows 版）；说明文字取自 `release-notes/<标签>.md`。

### 游戏内 MOD

`mods/` 下是游戏内 MOD 的源码。它们要用游戏自己的 `sts2.dll` 和 `0Harmony.dll` 编译，而游戏文件不能放进仓库，所以 CI 不编译它们；编译好的 DLL 放在 `src/Sts2Launcher.Core/BuiltinMods/`，随启动器一起发布。修改 MOD 后在本机重新编译：

```powershell
$env:STS2_REFERENCE_DIR = "C:\...\Slay the Spire 2\data_sts2_windows_x86_64"
.\mods\build-mods.ps1
```

## 项目结构

| 目录 | 内容 |
|---|---|
| `src/Sts2Launcher.Core` | 与界面无关的逻辑：游戏识别和导入、MOD 库、启动配置、启动流程、Steam 登录 / 下载 / 云存档（`Steam\`） |
| `src/Sts2Launcher.App` | Windows 界面（WPF）和两个版本共用的界面逻辑（`*ViewModel.cs`） |
| `src/Sts2Launcher.Mac` | macOS 界面（Avalonia） |
| `mac/` | macOS 打包脚本和 `Info.plist` |
| `mods/` | 游戏内 MOD 源码（局域网联机、启动器工具、超过 4 人联机） |
| `tests/Sts2Launcher.Core.Tests` | 单元测试，只使用临时生成的假游戏和假 MOD |

## 许可

MIT，见 [LICENSE](LICENSE)。

游戏内 MOD 的“快速重开”和超过 4 人时的营火、宝箱房布局改写自安卓启动器 [Sts2MobileLauncher](https://github.com/ModinMobileSTS/Sts2MobileLauncher) 的兼容包（MIT）；联机数据的加宽方式与 Remove Multiplayer Player Limit（CC0）相同。
