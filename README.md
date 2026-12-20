# 澄 · LiquidGlass

Windows 桌面工具，使用 C#、WPF 和 .NET 10 构建。顶部状态栏显示系统信息，左栏管理桌面快捷方式，右栏显示时钟、天气、系统监控和待办。

![四款主题的早期设计预览](design/Overview.png)

上图为设计稿。实际界面使用本机壁纸、应用图标和系统数据。

## 运行 v1.2.2

1. 在 Windows 11 x64 上安装 [.NET 10 桌面运行时（x64）](https://dotnet.microsoft.com/zh-cn/download/dotnet/10.0)。
2. 从 [Releases](https://github.com/hahaha48985/Cheng-LiquidGlass/releases) 下载 Cheng-1.2.2.zip，解压到可写目录，保留同目录中的 DLL 和 JSON 文件。
3. 运行 LiquidGlass.exe。点击顶栏的「澄」打开设置，通过托盘菜单退出。升级前请先退出正在运行的旧版。

## 使用

- 主题与外观提供澄澈、霜白、曜夜、极光，可分别保存透明度、模糊、折射和动效。重置只影响当前主题。
- 桌面处于前台时按 Ctrl+K 搜索快捷方式。点击分组标题收放，右键管理分组。两侧把手可以单独收起面板。
- 在「右侧挂件」里拖动排序或使用上下箭头，调整宽度和文字颜色后点击「应用挂件设置」。
- 点击待办旁的加号添加内容，Enter 保存，Esc 取消。
- 天气每 15 分钟检查更新，也可手动刷新。国内匹配到的城市优先查询中央气象台，备用源为 Open-Meteo。天气现象使用预报时会标注。网络或上游接口异常时可能显示缓存。

## 构建

在 Windows 上安装 .NET 10 SDK，在仓库根目录运行以下命令。

```powershell
dotnet build .\TopBar.csproj -c Release
.\bin\Release\net10.0-windows\LiquidGlass.exe
```

## 文件结构

- App.xaml.cs 负责窗口生命周期、后台刷新与全屏暂停。
- Controls 包含玻璃表面、光学折射、指针动效和天气图标。
- Windows 包含侧栏、挂件、设置和待办编辑界面。
- Services 包含桌面分组、背景采样、监控、天气和本地数据存储。
- Interop 封装 Windows Shell、音频、托盘和窗口接口。
- design 存放三份独立的 HTML 交互原型，可下载后用浏览器打开。示例内容不影响正式程序。图标授权信息随 HTML 文件提供。

## 数据和网络

设置、快捷方式布局、待办和天气缓存保存在本机 `%APPDATA%\LiquidGlass`。备份或迁移时请退出程序后复制该目录，不要提交到版本库。

玻璃效果会在本机采样桌面和相关窗口，快捷栏会读取用户和公共桌面。天气功能会向天气服务发送城市或坐标。城市留空时使用 IP 定位，可能访问 ipwho.is 和 ip-api.com，后者为 HTTP 备用接口。运行日志可能含本机路径，分享前请先检查。
