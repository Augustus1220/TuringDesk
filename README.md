# TuringDesk

TuringDesk 是一个面向 Windows 和图灵 C 型 5 寸副屏的独立项目。WPF 控制台提供开关屏、实时预览、方向、亮度和系统托盘。目标设备的 USB 工作接口是 `1D6B:0106`，面板尺寸为 480×800。

## 使用控制台

双击构建目录里的 `TuringDesk.exe`，选择「开启副屏」。方向、亮度及启动时自动唤醒会保存在本机。点击「缩到托盘」后，停止刷新桌面预览，副屏保持更新。双击托盘图标可重新打开窗口。关闭副屏后停止串口刷新，桌面仍可预览实时数据。

窗口顶部可选「跟随系统」「浅色」或「深色」。窗口、预览和副屏使用同一套黑白配色，外观选项会保存在本机。

CPU 和内存读取 Windows 计数，网速统计启用中的以太网和 Wi‑Fi。NVIDIA 显卡通过驱动的 NVML 接口读取负载和温度，不支持的指标显示为横线。

| 接口 | 用途 |
| --- | --- |
| `TuringPanel.Connect()` | 自动识别设备，按需唤醒并读取设备 ID |
| `PrepareDisplay()` | 退出内置媒体播放，准备接收实时画面 |
| `SetOrientation()` / `SetBrightness()` | 设置画面方向和亮度 |
| `Present()` | 发送与当前方向尺寸匹配的 BGRA32 全帧 |
| `PowerOff()` / `Dispose()` | 关闭屏幕并释放串口，或仅释放连接 |

串口操作应由一个后台工作线程按顺序调用。唤醒可能需要十几秒，连接期间请先退出占用设备的其他程序。

应用优先通过 `DisplaySession` 操作设备。用 `Configure()` 保存方向和亮度，再提交完整画面给 `Present()`。会话先发整帧，后续比较像素并选择数据量较小的刷新方式。已建立的连接出现 I/O 错误时，会重新发现一次设备并恢复设置，再补发当前整帧。关闭副屏后应暂停提交帧，下一次提交会尝试唤醒设备。

## 构建

在装有 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) 的 Windows 环境运行：

```powershell
dotnet build src/TuringDesk.Protocol -c Release
dotnet run --project tests/TuringDesk.Protocol.Checks -c Release
dotnet publish src/TuringDesk.Desktop -c Release -o dist/windows
```

`-- --hardware` 会额外用真实副屏验证握手、整帧与局部刷新、关屏和唤醒。该检查会暂时替换屏幕画面。

## 技术选型与开发顺序

1. **通信和可靠性。** C#、.NET 10 LTS 和 `System.IO.Ports`。使用包对照和断线模拟检查局部刷新及设置恢复，再通过实屏检查验证串口行为。
2. **Windows 桌面与托盘。** 使用 WPF/XAML 的原生控件、矢量和字体渲染，以设备状态和少量常用设置为主。窗口最小化到托盘时停掉桌面预览绘制。
3. **传感器和仪表盘。** 按需连接 Windows 性能数据源，温度可用独立的 LibreHardwareMonitor 适配器。屏幕采用固定分辨率的 BGRA 缓冲，先用 WPF `DrawingVisual` 与 `RenderTargetBitmap` 实现绘制，按 1–2 秒采样。缓存文字、静态背景和最近一分钟的数据，只有变化时才更新屏幕。
4. **主题与扩展。** 先做 JSON 布局、可选指标和导入导出。对空闲和监控两种状态测量 CPU、内存和 USB 流量，再决定是否更换绘图库或增加动画。

上游来源、版权与修改说明见 [NOTICE.md](NOTICE.md)。本项目使用 [GPL-3.0-or-later](LICENSE)。
