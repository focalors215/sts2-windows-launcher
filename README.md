# 杀戮尖塔 2 启动器（Windows）

一个原生 Windows 启动器，用来管理《杀戮尖塔 2》电脑版的多个版本、启动配置和 MOD。功能参照安卓启动器 [Sts2MobileLauncher](https://github.com/ModinMobileSTS/Sts2MobileLauncher)，代码是用 C# 重新编写的，不包含任何游戏文件。

> 非官方项目，与 Mega Crit 无关。你需要自己拥有正版游戏。

## 当前功能（第一阶段）

- **游戏版本**：自动查找 Steam 版；添加已有的游戏文件夹；把电脑版游戏压缩包导入为独立副本，多个版本可以并存。会识别并拒绝安卓专用的游戏包。
- **启动配置**：每个配置选择一个游戏版本、一组 MOD 和加载顺序、启动参数。可以新建、复制、重命名、删除。
- **MOD 库**：从压缩包、文件夹或单个文件导入；同名 MOD 可选择替换；显示版本、作者和前置 MOD。
- **启动前检查**：缺少前置、前置未启用、前置顺序靠后、游戏版本过低、与手动安装的 MOD 冲突。
- **启动**：把配置里的 MOD 放进游戏的 `mods\_sts2launcher\`（每次启动重建，手动放进 `mods` 的 MOD 不受影响），在游戏的 `settings.save` 里打开 MOD 并设定顺序（修改前备份为 `settings.save.sts2launcher.bak`），然后启动游戏。Steam 版默认通过 Steam 客户端启动。

后续阶段：Steam 登录与下载指定版本、Steam 云存档、创意工坊、NexusMods、WebDAV、存档快照、日志分析、按配置隔离存档、局域网联机等游戏内功能。

## 数据存放位置

- 启动器数据：`%LOCALAPPDATA%\Sts2Launcher\`（配置 `launcher.json`、MOD 库 `mods\`、导入的游戏 `games\`）。
- 便携模式：在 `Sts2Launcher.exe` 旁边放一个空的 `portable.txt`，数据会放在旁边的 `data\` 里。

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

推送到 GitHub 后，Actions 会在 Windows 上自动构建、测试，并上传 `Sts2Launcher.exe`。

## 项目结构

| 目录 | 内容 |
|---|---|
| `src/Sts2Launcher.Core` | 与界面无关的逻辑：游戏识别和导入、MOD 库、启动配置、启动流程 |
| `src/Sts2Launcher.App` | WPF 界面 |
| `tests/Sts2Launcher.Core.Tests` | 单元测试，只使用临时生成的假游戏和假 MOD |

## 许可

MIT，见 [LICENSE](LICENSE)。
