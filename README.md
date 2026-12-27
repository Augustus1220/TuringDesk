# TuringDesk

TuringDesk 是一个面向 Windows 和图灵 C 型 5 寸副屏的独立项目。WPF 控制台提供开关屏、实时预览、方向、亮度和系统托盘。目标设备的 USB 工作接口是 `1D6B:0106`，面板尺寸为 480×800。

## 使用控制台

双击构建目录里的 `TuringDesk.exe`，选择「开启副屏」。方向、亮度及启动时自动唤醒会保存在本机。点击「缩到托盘」后，停止刷新桌面预览，副屏保持更新。双击托盘图标可重新打开窗口。关闭副屏后停止串口刷新，桌面仍可预览实时数据。

退出 TuringDesk 或正常关闭、重启 Windows 时，程序会停止刷新并向已连接的副屏发送关屏命令。

窗口顶部可选「跟随系统」「浅色」或「深色」。窗口、预览和副屏使用同一套黑白配色，外观选项会保存在本机。

CPU 和内存读取 Windows 计数，网速统计启用中的以太网和 Wi‑Fi。NVIDIA 显卡通过驱动的 NVML 接口读取负载、温度、频率、显存和功耗。

程序内置 LibreHardwareMonitor 采集 CPU 温度、频率、封装功耗、支持的核心电压及各 DIMM 温度。核心电压缺失时可以从 HWiNFO 的实际供电遥测补足。能否获得数值取决于硬件和系统中可用的驱动。具体来源可在传感器列表查看。

主窗口底部的「传感器」列出读数、数据源和布局指标 ID。可搜索指标或来源，选择一项后点「加入画布」，新卡片会在当前方向的画布中选中，确认布局后即可应用到副屏。

| 可选数据源 | 指标 | 启用方式 |
| --- | --- | --- |
| [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) | CPU 温度、频率、核心电压和封装功耗，GPU 核心电压，两根 DIMM 的温度 | 在 LibreHardwareMonitor 中运行 Web Server，监听地址选 `127.0.0.1`，端口选 `8085`。TuringDesk 读取该地址的 `/data.json` |
| [MSI Afterburner（小飞机）](https://www.msi.com/Landing/afterburner/graphics-cards) | CPU 温度、频率、封装功耗和 GPU 核心电压 | 保持 Afterburner 运行，并在「设置 → 监控」启用所需指标。TuringDesk 读取监控共享内存 |
| [HWiNFO](https://www.hwinfo.com/) | 默认补足 CPU 温度、频率、封装功耗、核心电压和 DIMM 温度；开启优先模式可读取更多指标 | 见下方首次配置 |
| [Intel PresentMon](https://github.com/GameTechDev/PresentMon) | 游戏帧率（FPS） | 随 TuringDesk 提供，后台通过 Windows ETW 采集呈现帧间隔，优先跟踪正在渲染的游戏 |

读数取决于硬件、驱动以及监控工具导出的指标。没有读数时，布局显示「—」，传感器列表会标明数据源的连接状态，并为缺失的 CPU 电压和 DIMM 温度提供说明。

### HWiNFO 优先模式

1. 单独安装或解压 [HWiNFO 64](https://www.hwinfo.com/download/)，以管理员身份打开。选择 **Sensors-only**，并在 HWiNFO 的主设置里启用 **Minimize Sensors on Startup** 和 **Auto Start**。Auto Start 会注册 HWiNFO 自己的 Windows 任务。TuringDesk 启动时可调用该任务，HWiNFO 已在当前会话运行时会直接读取。便携版也可使用该任务，配置后请保留程序位置。如果没有 HWiNFO 任务，也可由管理员单独将官方便携版放入 `%ProgramFiles%\TuringDesk\HWiNFO\HWiNFO64.exe`，设置仅传感器模式、隐藏欢迎页和启动时最小化。开启优先模式后，TuringDesk 会在启动时尝试打开这份副本。
2. 在 HWiNFO 的传感器设置中打开 **HWiNFO Gadget → Enable reporting to Gadget**。给需要的读数勾选 **Report value in Gadget**。可保留默认的 2 秒采样，CPU 支持中文标签，包括「平均有效频率」「CPU 封装功率」「CPU VDDCR_VDD 电压 (SVI3 TFN)」。请勿将 VRM 温度、SoC 电压或 VID 当作核心电压。优先选用 Tctl/Tdie，缺少时可显示 CCD1 (Tdie)，两者测温位置不同。

   | 分类 | 建议导出 |
   | --- | --- |
   | CPU | `Total CPU Usage`、`CPU (Tctl/Tdie)`（AMD）或温度分组下的 `CPU Package`（Intel）、`Average Effective Clock`、`CPU Package Power`、`CPU VDDCR_VDD Voltage (SVI3 TFN)`（兼容的 AMD CPU） |
   | GPU | `GPU Core Load`、`GPU Temperature`、`GPU Clock`、`GPU Memory Clock`、`GPU Power`、`GPU Core Voltage`、`GPU Memory Allocated`，以及硬件有提供时的 `GPU Memory Total` |
   | 内存 | `Physical Memory Load`、`Physical Memory Used`，以及两根内存条各自的 `SPD Hub Temperature` |

3. 在 TuringDesk 主窗口打开「优先使用 HWiNFO」。传感器列表会显示实际来源。读数缺失或停止更新时会自动尝试其他来源，网速由 Windows 统计。RTX 4070 Ti SUPER 的 GDDR6X 显存频率换算到 TuringDesk 原用的 NVML 显示口径。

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

黑白竖屏模板在右上角显示 FPS，现有未编辑的内置布局及开机模板也会更新。PresentMon 持续采集各进程的呈现帧间隔，按每个进程的主要交换链求平均。自动优先选择 Steam、Xbox、GOG 或 Epic 游戏库中的活跃进程，也支持前台渲染应用。游戏切到后台但仍输出帧时，可继续显示真实帧率，传感器列表会标明当前进程。暂时没有新的渲染事件时显示「—」。退出 TuringDesk 时关闭采集，缩到托盘且副屏关闭时暂停采集。PresentMon 2.6.1 随程序提供，无需 RTSS 或额外安装。自定义布局可在传感器列表中选择「游戏帧率 (FPS)」加入画布。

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
3. **传感器和仪表盘。** 按需连接 Windows 性能数据源，温度可用独立的 LibreHardwareMonitor 适配器。屏幕采用固定分辨率的 BGRA 缓冲，先用 WPF `DrawingVisual` 与 `RenderTargetBitmap` 实现绘制，按 1–2 秒采样。缓存文字、静态背景和最近一分钟的数据，只有变化时才更新屏幕。
4. **主题与扩展。** 先做 JSON 布局、可选指标和导入导出。对空闲和监控两种状态测量 CPU、内存和 USB 流量，再决定是否更换绘图库或增加动画。

上游来源、版权与修改说明见 [NOTICE.md](NOTICE.md)。本项目使用 [GPL-3.0-or-later](LICENSE)。
