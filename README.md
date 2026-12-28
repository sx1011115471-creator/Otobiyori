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

0.19.26 会结合游戏画面和本机的 `TslGame.log` 判断对局状态。

- 常规大逃杀和排位的单排、双排、四排，连续两次识别到运输机座位图后暂停。若错过座位图，播放器会在日志显示地图载入约 90 秒后暂停。
- 激战大逃杀、团队死斗和其他街机模式，检测到进服和地图载入两条日志后，约 2 秒暂停。触发时间受游戏写入日志的速度影响。

识别到结算画面、大厅、离局日志或游戏退出时，播放器会从原进度恢复本次自动暂停的曲目。手动暂停或切歌后，以你的操作为准。

音日和仅在 PUBG 位于前台时通过 Windows DXGI 读取局部画面，画面只在内存中处理。切回音日和后，可以在开关下方查看识别状态。若独占全屏下持续读不到画面，可尝试无边框窗口模式。

## 音频与第三方素材

支持 MP3、WAV、WMA、M4A、AAC、FLAC 和 Ogg Vorbis，可导入 M3U、M3U8 本地歌单。网络搜索的播放和下载能力由各来源提供。

## 许可证

音日和的原创代码采用 [MIT 许可证](LICENSE)，署名 `BY @YUZUCREATION`。第三方代码、字体和图标按各自的许可证使用，详见 [第三方许可与来源](Assets/ThirdParty/Sources.txt)。
