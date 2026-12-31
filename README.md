# 音日和 · Otobiyori MusicPlayer

音日和是基于 .NET 10 和 WPF 的 Windows 音乐播放器。它支持本地曲库、歌单管理、网络聚合搜索、同步歌词、输出设备选择、均衡器和托盘播放控制。

## 构建

安装 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)，在 Windows 上进入项目目录运行以下命令。

```powershell
dotnet publish .\Otobiyori.csproj -c Release -r win-x64 --self-contained true -o .\dist\Otobiyori
```

启动 `dist\Otobiyori\Otobiyori.exe`。网易云内嵌授权页需要 Microsoft Edge WebView2 Runtime。

## PUBG 对局自动暂停

在「设置 → 播放」打开「PUBG 对局中暂停音乐」即可使用，无需安装 Overwolf。该选项默认关闭。

音日和通过本机画面识别开局，用 `TslGame.log` 辅助判断游戏模式和离局时间。进入地图和赛前倒计时期间，音乐继续播放。

- 匹配、排位和激战大逃杀会识别运输机座位图与队友旁的飞机图标。若飞机图标被遮挡，还可根据倒计时最后一秒结束时的画面变化推断登机。
- 团队死斗在开局倒计时结束、顶部比赛计时器开始计时时暂停。中途加入时，直接识别正在进行的比赛计时和比分。

开局时，音量在 0.8 秒内淡出，随后暂停。0.19.28 会核对结算标题、排名或比分面板及底部操作按钮。连续约 2 秒确认同一类结算页或大厅后，音乐从原进度淡入，耗时 1.2 秒。检测到本局新的离局记录或确认游戏已退出时，也会恢复播放。

联动的淡入淡出独立于普通播放的「音乐淡入淡出」设置。手动暂停或切歌后，以你的操作为准。

音日和仅在 PUBG 位于前台时通过 Windows DXGI 读取局部画面，画面只在内存中处理。切回音日和后，可以在开关下方查看识别状态。若独占全屏下持续读不到画面，可尝试无边框窗口模式。

## 音频与第三方素材

支持 MP3、WAV、WMA、M4A、AAC、FLAC 和 Ogg Vorbis，可导入 M3U、M3U8 本地歌单。网络搜索的播放和下载能力由各来源提供。

## 许可证

音日和的原创代码采用 [MIT 许可证](LICENSE)，署名 `@daoko`。第三方代码、字体和图标按各自的许可证使用，详见 [第三方许可与来源](Assets/ThirdParty/Sources.txt)。
