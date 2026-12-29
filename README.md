# TuringDesk

TuringDesk 是一个面向 Windows 和图灵 C 型 5 寸副屏的独立项目。WPF 控制台提供开关屏、实时预览、方向、亮度和系统托盘。目标设备的 USB 工作接口是 `1D6B:0106`，面板尺寸为 480×800。

## 使用控制台

双击构建目录里的 `TuringDesk.exe`，选择「开启副屏」。方向、亮度及启动时自动唤醒会保存在本机。点击「缩到托盘」后，停止刷新桌面预览，副屏保持更新。双击托盘图标可重新打开窗口。关闭副屏后停止串口刷新，桌面仍可预览实时数据。

退出 TuringDesk 或正常关闭、重启 Windows 时，程序会停止刷新并向已连接的副屏发送关屏命令。

窗口顶部可选「跟随系统」「浅色」或「深色」。窗口、预览和副屏使用同一套黑白配色，外观选项会保存在本机。

### HWiNFO 单一数据源

硬件传感器与 FPS 仅读取 HWiNFO 小工具导出。仅 CPU 占用、物理内存和网速缺失时使用 Windows 计数。程序不再附带独立的 PresentMon 或 LibreHardwareMonitor。

1. 单独安装或解压 [HWiNFO 64](https://www.hwinfo.com/download/)，以管理员身份打开。选择 **Sensors-only**，并在 HWiNFO 的主设置里启用 **Minimize Sensors on Startup** 和 **Auto Start**。Auto Start 会注册 HWiNFO 自己的 Windows 任务。TuringDesk 启动时可调用该任务，HWiNFO 已在当前会话运行时会直接读取。便携版也可使用该任务，配置后请保留程序位置。如果没有 HWiNFO 任务，也可由管理员单独将官方便携版放入 `%ProgramFiles%\TuringDesk\HWiNFO\HWiNFO64.exe`，设置仅传感器模式、隐藏欢迎页和启动时最小化。TuringDesk 会在启动时尝试打开这份副本。
2. 在 HWiNFO 的传感器设置中打开 **HWiNFO Gadget → Enable reporting to Gadget**。给需要的读数勾选 **Report value in Gadget**。可保留默认的 2 秒采样，CPU 支持中文标签，包括「平均有效频率」「CPU 封装功率」「CPU VDDCR_VDD 电压 (SVI3 TFN)」。请勿将 VRM 温度、SoC 电压或 VID 当作核心电压。优先选用 Tctl/Tdie，缺少时可显示 CCD1 (Tdie)，两者测温位置不同。

   | 分类 | 建议导出 |
   | --- | --- |
   | CPU | `Total CPU Usage`、`CPU (Tctl/Tdie)`（AMD）或温度分组下的 `CPU Package`（Intel）、`Average Effective Clock`、`CPU Package Power`、`CPU VDDCR_VDD Voltage (SVI3 TFN)`（兼容的 AMD CPU） |
   | GPU | `GPU Core Load`、`GPU Temperature`、`GPU Clock`、`GPU Memory Clock`、`GPU Power`、`GPU Core Voltage`、`GPU Memory Allocated`，以及硬件有提供时的 `GPU Memory Total` |
   | 内存 | `Physical Memory Load`、`Physical Memory Used`，以及两根内存条各自的 `SPD Hub Temperature` |
   | 帧率 | `PresentMon [游戏进程]` 分组下的 `Framerate Presented`（没有时可用 `Framerate Displayed`；显示口径可能被桌面合成限制） |
   | 网络 | 网卡分组下的 `Current DL Rate`、`Current UP Rate`（可选；未导出时网速由 Windows 统计） |

3. 在同一张显卡下导出「分配显存」和「可用显存」。两者相加可得到总容量。仅有「显存使用」时可以显示进度条，无法推算容量。

HWiNFO 64 免费版可供个人非商业使用。其 12 小时限制适用于共享内存，TuringDesk 使用独立的 Gadget 注册表导出。TuringDesk 的 GitHub 仓库和构建包仅提供本项目程序。再分发或捆绑 HWiNFO 本体需作者明确许可。参见 [官方版本对比](https://www.hwinfo.com/licenses/)、[许可条款](https://www.hwinfo.com/files/license.pdf)和 [Gadget 配置示例](https://docs.rainmeter.net/tips/hwinfo/)。

## 自定义副屏

点击「快捷卡片」可修改标题和底部三张指标卡。传感器列表中的指标也可在这里选用。

也可以「复制 AI 提示词」，在你使用的 AI 中填写需求，然后复制返回的 JSON。在软件里点「导入剪贴板 JSON」，确认后「应用到副屏」。布局导入和持久化在本机完成。可从 [布局模板](docs/layout-template.json) 手动修改。

「坐标画布」以左上角为原点，按像素编辑当前方向的 480×800 或 800×480 面板。支持卡片、进度条、细进度条、圆形统计、折线、数字、自定义文字和背景块，并可选本地图片作为底图。拖动选框定位或缩放，也可输入坐标和尺寸。按 Ctrl 多选可对齐或统一宽高。横竖屏独立保存，手动编辑与 AI 使用同一份 [画布模板](docs/canvas-template.json)。

### 5 寸竖屏示例

| Ryzen 7 7800X3D + RTX 4070 Ti SUPER | 布局 | 示例读数 |
| --- | --- | --- |
| 黑色版 | [JSON](docs/themes/7800x3d-4070-ti-super-dark.json) | [预览](docs/themes/7800x3d-4070-ti-super-dark.png) |
| 白色版 | [JSON](docs/themes/7800x3d-4070-ti-super-light.json) | [预览](docs/themes/7800x3d-4070-ti-super-light.png) |
| 初版 | [JSON](docs/themes/7800x3d-4070-ti-super.json) | [预览](docs/themes/7800x3d-4070-ti-super.png) |

黑色和白色布局已内置。点主窗口实时预览旁的「模板」，在模板库选择布局并实时预览，再点「应用到副屏」或「设为开机模板」。当前布局可命名并保存副本。坐标画布的「模板库」可保存正在编辑的布局，也可载入同方向的模板继续调整。内置模板的文字和 CPU、GPU、内存图标都是可编辑组件。表里的 JSON 可用于分享和手动导入。

黑白英文版的 CPU、GPU 和内存占用都使用蓝绿渐变细进度条。温度用低饱和度的冷暖色区分。色彩量程可在组件属性中调整。未取得读数时显示「—」，进度条只保留底轨。内存和显存容量按 1024 进位，界面统一标为 GB。

右上角 FPS 读取 HWiNFO 的「帧率 Presented (avg)」，也兼容英文标签。请检查传感器列表中的进程名。只检测到 dwm.exe、ChatGPT.exe 等已过滤的桌面程序或没有有效帧率时显示「—」。

## 管理员与登录启动

桌面版打开时会请求管理员权限。「登录 Windows 时启动」会在 Program Files 保存受保护的副本，并为当前用户创建任务计划。手动打开较新的便携版时，已启用的登录任务会更新到新版。「登录启动时静默进托盘」只影响登录启动，也可用 `--silent` 手动启动到托盘。

应用内置或自定义模板后，可在显示设置中选择「固定当前为开机模板」。登录启动时会使用保存的布局和方向。之后临时切换布局可以照常使用，下次登录仍会载入固定模板。选择「取消固定」后，登录启动会使用上次保存的布局。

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
dotnet run --project tests/TuringDesk.Sensors.Checks -c Release
dotnet publish src/TuringDesk.Desktop -c Release -o dist/windows
```

`-- --hardware` 会额外用真实副屏验证握手、整帧与局部刷新、关屏和唤醒。该检查会暂时替换屏幕画面。

## 技术选型与开发顺序

1. **通信和可靠性。** C#、.NET 10 LTS 和 `System.IO.Ports`。使用包对照和断线模拟检查局部刷新及设置恢复，再通过实屏检查验证串口行为。
2. **Windows 桌面与托盘。** 使用 WPF/XAML 的原生控件、矢量和字体渲染，以设备状态和少量常用设置为主。窗口最小化到托盘时停掉桌面预览绘制。
3. **传感器和仪表盘。** 从 HWiNFO 读取传感器数据。屏幕采用固定分辨率的 BGRA 缓冲，先用 WPF `DrawingVisual` 与 `RenderTargetBitmap` 实现绘制，按 1–2 秒采样。缓存文字、静态背景和最近一分钟的数据，只有变化时才更新屏幕。
4. **主题与扩展。** 先做 JSON 布局、可选指标和导入导出。对空闲和监控两种状态测量 CPU、内存和 USB 流量，再决定是否更换绘图库或增加动画。

上游来源、版权与修改说明见 [NOTICE.md](NOTICE.md)。本项目使用 [GPL-3.0-or-later](LICENSE)。
