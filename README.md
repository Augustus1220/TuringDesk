# TuringDesk

TuringDesk 是一个面向 Windows 和图灵 C 型 5 寸副屏的独立项目。当前里程碑是 **设备通信库**，后续将在这个接口之上开发桌面窗口、传感器和仪表盘。目标设备的 USB 工作接口是 `1D6B:0106`，面板尺寸为 480×800。

| 接口 | 用途 |
| --- | --- |
| `TuringPanel.Connect()` | 自动识别设备，按需唤醒并读取设备 ID |
| `PrepareDisplay()` | 退出内置媒体播放，准备接收实时画面 |
| `SetOrientation()` / `SetBrightness()` | 设置画面方向和亮度 |
| `Present()` | 发送与当前方向尺寸匹配的 BGRA32 全帧 |
| `PowerOff()` / `Dispose()` | 关闭屏幕并释放串口，或仅释放连接 |

串口操作应由一个后台工作线程按顺序调用。唤醒可能需要十几秒，连接期间请先退出占用设备的其他程序。

## 构建

在装有 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) 的 Windows 环境运行：

```powershell
dotnet build src/TuringDesk.Protocol -c Release
```

## 技术选型与开发顺序

1. **通信和可靠性。** C#、.NET 10 LTS 和 `System.IO.Ports`。先验证关屏、唤醒、拔插和重连，再实现变化区域更新，降低持续刷新时的串口流量。
2. **Windows 桌面与托盘。** 使用 WPF/XAML 的原生控件、矢量和字体渲染，以设备状态和少量常用设置为主。窗口最小化到托盘时停掉桌面预览绘制。
3. **传感器和仪表盘。** 按需连接 Windows 性能数据源，温度可用独立的 LibreHardwareMonitor 适配器。屏幕采用固定分辨率的 BGRA 缓冲，先用 WPF `DrawingVisual` 与 `RenderTargetBitmap` 实现绘制，按 1–2 秒采样。缓存文字、静态背景和最近一分钟的数据，只有变化时才更新屏幕。
4. **主题与扩展。** 先做 JSON 布局、可选指标和导入导出。对空闲和监控两种状态测量 CPU、内存和 USB 流量，再决定是否更换绘图库或增加动画。

上游来源、版权与修改说明见 [NOTICE.md](NOTICE.md)。本项目使用 [GPL-3.0-or-later](LICENSE)。
