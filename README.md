# 音日和 · Otobiyori MusicPlayer

音日和是基于 .NET 10 和 WPF 的 Windows 音乐播放器。它支持本地曲库、歌单管理、网络聚合搜索、同步歌词、输出设备选择、均衡器和托盘播放控制。

## 构建

安装 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)，在 Windows 上进入项目目录运行以下命令。

```powershell
dotnet publish .\Otobiyori.csproj -c Release -r win-x64 --self-contained true -o .\dist\Otobiyori
```

启动 `dist\Otobiyori\Otobiyori.exe`。网易云内嵌授权页需要 Microsoft Edge WebView2 Runtime。PUBG 自动暂停是可选功能，默认关闭，随发布目录附有 Overwolf 组件和使用说明。

## 音频与第三方素材

支持 MP3、WAV、WMA、M4A、AAC、FLAC 和 Ogg Vorbis，可导入 M3U、M3U8 本地歌单。网络搜索的播放和下载能力由各来源提供。

## 许可证

音日和的原创代码采用 [MIT 许可证](LICENSE)，署名 `BY @YUZUCREATION`。第三方代码、字体和图标按各自的许可证使用，详见 [第三方许可与来源](Assets/ThirdParty/Sources.txt)。
