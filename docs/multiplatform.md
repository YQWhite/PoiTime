# macOS / Linux 与每小时随机报时

Windows 继续使用原有 `PoiTime.sln`、.NET Framework 4.7.2、WinForms 托盘与 NAudio。
新增 `PoiTime.Portable.slnx` 使用 .NET 10，在 macOS/Linux 以命令行常驻方式运行。
两种入口编译同一份 `Shared/VoiceLibrary.cs`，共享语音包格式、固定角色、每小时随机和报时去重逻辑。

| 功能 | Windows 托盘版 | macOS / Linux 跨平台版 |
| --- | --- | --- |
| 固定角色、自定义小时/分钟、特殊日期语音 | 支持 | 支持 |
| 每小时随机角色 | 选择语音包 → 勾选“每小时随机角色” → 确定 | `random on` |
| 下载 kcwiki 的 24 条整点 MP3 | 图形下载器 | `download ID NAME` |
| 重载配置 | 托盘菜单 | 每 5 秒自动重载 |
| 开机/登录启动 | 保留原有 HKCU Run 注册 | 可选配置下方的用户服务模板 |
| 托盘、图形选择器、弹窗 | 保留 | 暂无；使用命令和终端日志 |
| 播放器 | NAudio | macOS：系统 afplay；Linux：ffplay |

## 配置和随机规则

旧 `{"id":"144"}` 无需修改，默认使用固定角色。
开启随机模式的配置为：

```json
{
  "id": "144",
  "randomVoices": true
}
```

- 每个本地自然小时独立随机一次，候选是 `voices/<id>/config.json` 中配置了该小时 `minute: 0` 且文件存在的角色。连续两小时允许抽到同一个角色；只有一个候选时使用该角色。
- 同一小时保持角色，候选为空时跳过该小时，不联网下载或更改固定角色 ID。首次在半点启动也只使用本小时角色，不补播已过的整点。
- 固定模式保留任意分钟的自定义报时；随机模式也可播放选中角色本小时的其他分钟条目。
- 每秒检查时间，允许本分钟内延迟触发；同一分钟只播放一条配置，日期包含在去重记录中，次日正常报时。睡眠期间已错过的分钟不补播。
- 配置重载及模式切换保留本进程的去重记录；进程重启会重新选择角色，也可能再次播放当前分钟。
- 无效 JSON 的语音包会被跳过并记录提示；缺失文件、无效时间和越出角色目录的文件路径不参加调度。
- `special` 保留 `yyyy-MM-dd` 和 `fileName` 格式，在启动时检查当前角色，使用包内 `lastSpecialPlayed.txt` 避免当日再次播放；与旧版一样，在发起播放前记录日期。
- Windows 添加或手动修改语音包后使用“重载配置”；跨平台版会每 5 秒重新扫描。数据目录和语音包需要当前用户可读写。

## 构建与使用

先安装 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)。Linux 另外安装含 `ffplay` 的 FFmpeg，并确认 `ffplay -version` 能运行。macOS 使用 `/usr/bin/afplay`。
播放器调用遵循 [FFplay 文档](https://ffmpeg.org/ffplay.html)，以参数列表传递路径，不经过 shell。

```sh
dotnet build PoiTime.Portable.slnx -c Release
dotnet run --project src/PoiTime.Portable -- --help
```

下面示例的 `./PoiTime.Portable` 是部署输出中的可执行文件；从源码运行时，可替换为 `dotnet run --project src/PoiTime.Portable --`。
`--data-dir` 必须写在命令之前。建议给跨平台版指定一个固定的可写目录，复制原来的 `config.json` 和 `voices` 到其中即可。
不指定时使用可执行文件所在目录，而非终端当前目录。

```sh
./PoiTime.Portable --data-dir "/absolute/path/PoiTimeData" list
./PoiTime.Portable --data-dir "/absolute/path/PoiTimeData" download 080a "时雨改"
./PoiTime.Portable --data-dir "/absolute/path/PoiTimeData" select 080a
./PoiTime.Portable --data-dir "/absolute/path/PoiTimeData" random on
./PoiTime.Portable --data-dir "/absolute/path/PoiTimeData" run
```

`random off` 恢复配置里保存的固定 ID；旧随机配置若 ID 为空则恢复默认 `144`，如未下载请再执行 `select ID`。
`download` 拒绝覆盖已存在的角色目录，完整下载成功后才把临时目录改名为目标目录；失败或取消会清理本次临时目录。
源站需使用正确的 kcwiki 改装编号，并有全部 24 条文件；下载不会验证 MP3 解码，播放时才会报告格式错误。

`run` 默认在前台运行，Ctrl+C / SIGTERM 退出，并对同一数据目录限制单个跨平台进程。
使用 `run --once --dry-run` 检查当前分钟并输出路径，不播放声音，也不写特殊日期已播放记录。
`--once` 的播放失败返回非零退出码；常驻模式记录播放错误并继续等候下一次报时。

可在本地生成部署目录（这条命令不向网络发布）：

```sh
dotnet publish src/PoiTime.Portable -c Release -r osx-arm64 --self-contained true -o work/deploy/osx-arm64
```

按目标机器将 RID 替换为 `osx-x64`、`linux-x64` 或 `linux-arm64`。这些是 [.NET 支持的 RID](https://learn.microsoft.com/en-us/dotnet/core/rid-catalog)。
`--self-contained true` 打包 .NET 运行时；使用 `false` 时目标机需要 .NET 10 Runtime。
Linux 仍需要 FFmpeg 和可用的用户音频会话；无桌面或无音频设备的服务器不保证能播放。

## 可选登录自启

以下模板需要用户自行安装；程序不会自动写入 macOS/Linux 的启动项。所有占位符应改为绝对路径。

Linux 可将 [poitime.service.example](poitime.service.example) 保存为 `~/.config/systemd/user/poitime.service`，修改路径后执行：

```sh
systemctl --user daemon-reload
systemctl --user enable --now poitime.service
journalctl --user -u poitime.service -f
# 停用
systemctl --user disable --now poitime.service
```

用户音频服务应已启动，服务进程的 PATH 需能找到 ffplay。使用桌面会话的用户服务，不要作为 root 系统服务运行。

macOS 可将 [cn.yqwhite.poitime.plist.example](cn.yqwhite.poitime.plist.example) 保存为 `~/Library/LaunchAgents/cn.yqwhite.poitime.plist`，修改可执行文件、数据及日志路径后，重新登录即可启动。
需要立即生效时可执行：

```sh
launchctl bootstrap "gui/$(id -u)" "$HOME/Library/LaunchAgents/cn.yqwhite.poitime.plist"
# 停用当前任务，然后移走该 plist 可避免下次登录启动
launchctl bootout "gui/$(id -u)" "$HOME/Library/LaunchAgents/cn.yqwhite.poitime.plist"
```

## 测试

```sh
dotnet run --project tests/PoiTime.Tests -c Release
```

这是不依赖第三方测试框架的回归测试程序，失败时返回非零退出码，包含真实 CLI 子进程检查和模拟 HTTP 下载，不会访问 kcwiki。

Windows 另外运行：

```powershell
dotnet build PoiTime.csproj -c Release
dotnet build tests/PoiTime.WindowsSmoke -c Release
& tests/PoiTime.WindowsSmoke/bin/Release/net472/PoiTime.WindowsSmoke.exe
```

冒烟检查创建短暂的选择窗体和托盘图标，禁用自启注册，仅使用测试输出目录中的夹具；不播放音频，不修改实际应用配置。
`.github/workflows/build.yml` 定义 Windows、macOS、Linux 的构建及回归测试，当前本地修改不会触发远端运行。
交叉构建只能检查依赖和目标主机生成；真实音频、macOS 登录项与 Linux 用户服务仍需在目标机器验证。
