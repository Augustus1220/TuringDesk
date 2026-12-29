// SPDX-License-Identifier: GPL-3.0-or-later

using TuringDesk.Desktop;

var dimmReadings = new Dictionary<string, SensorReading>();
var gadget = new Dictionary<string, string>
{
    ["Sensor0"] = "CPU [#0]: AMD Ryzen 7 7800X3D: Enhanced",
    ["Label0"] = "CPU VDDCR_VDD Voltage (SVI3 TFN)", ["Value0"] = "1,181 V",
    ["Sensor1"] = "DDR5 DIMM [#2]", ["Label1"] = "SPD Hub Temperature", ["Value1"] = "43.5 ℃",
    ["Sensor2"] = "DDR5 DIMM [#1]", ["Label2"] = "SPD Hub Temperature", ["Value2"] = "41.0 °C",
    ["Sensor3"] = "GPU [#0]", ["Label3"] = "DIMM Temperature", ["Value3"] = "90.0 °C",
};
Expect(ExternalSensors.ReadHwInfo(gadget.Keys, key => gadget.GetValueOrDefault(key), dimmReadings) &&
       dimmReadings["cpu-voltage"] == new SensorReading(1.181, ExternalSensors.HwInfo,
           "CPU [#0]: AMD Ryzen 7 7800X3D: Enhanced · CPU VDDCR_VDD Voltage (SVI3 TFN)") &&
       dimmReadings["dimm-1-temperature"].Value == 41 && dimmReadings["dimm-2-temperature"].Source == ExternalSensors.HwInfo,
    "HWiNFO resolves core voltage and two separate DIMM values without using GPU temperatures");

const string hwCpu = "CPU [#0]: AMD Ryzen 7 7800X3D: Enhanced";
const string hwGpu = "GPU [#1]: NVIDIA GeForce RTX 4070 Ti SUPER";
AddGadget(4, hwCpu, "CPU Die (average)", "56 °C");
AddGadget(5, hwCpu, "CPU (Tctl/Tdie)", "61,4 °C");
AddGadget(6, hwCpu, "Average Effective Clock", "4,321.2 MHz");
AddGadget(7, hwCpu, "CPU Package Power", "58.0 W");
AddGadget(8, hwCpu, "Total CPU Usage", "15.0 %");
AddGadget(9, "GPU [#0]: AMD Radeon Graphics", "GPU Temperature", "34 °C");
AddGadget(10, "GPU [#0]: AMD Radeon Graphics", "GPU Core Load", "50 %");
AddGadget(11, hwGpu, "GPU Core Load", "5.0 %");
AddGadget(12, hwGpu, "GPU Core Voltage", "935 mV");
AddGadget(13, hwGpu, "GPU Memory Allocated", "7,987 MB");
AddGadget(14, hwGpu, "GPU Memory Total", "16,384.0 MB");
AddGadget(15, hwGpu, "GPU Memory Clock", "1,312.7 MHz", "1312.625");
AddGadget(16, "System: Board", "Physical Memory Used", "20,4 GB");
AddGadget(17, hwGpu, "GPU Temperature", "N/A");
var hwReadings = new Dictionary<string, SensorReading>();
Expect(ExternalSensors.ReadHwInfo(gadget.Keys, key => gadget.GetValueOrDefault(key), hwReadings) &&
       hwReadings["cpu-temperature"].Value == 61.4 && hwReadings["cpu-clock"].Value == 4321.2 &&
       hwReadings["cpu-package-power"].Value == 58 && hwReadings["cpu-load"].Value == 15,
    "HWiNFO maps CPU labels, prioritizes control temperature and handles decimal formats");
Expect(hwReadings["gpu-load"].Value == 5 && hwReadings["gpu-voltage"].Value == 0.935 &&
       hwReadings["gpu-vram-used"].Value == 7987L * 1024 * 1024 && hwReadings["gpu-vram-total"].Value == 16L * 1024 * 1024 * 1024 &&
       hwReadings["gpu-memory-clock"].Value == 10501 && !hwReadings.ContainsKey("gpu-temperature"),
    "HWiNFO selects the NVIDIA adapter as a unit and normalizes its memory clock and capacities");
Expect(Math.Abs(hwReadings["memory-used"].Value / (1024L * 1024 * 1024) - 20.4) < 0.001,
    "HWiNFO maps physical memory independently of GPU memory");

gadget.Clear();
AddGadget(0, hwCpu, "CPU VDDCR_VDD VRM (SVI3 TFN)", "40.3 °C");
AddGadget(1, hwCpu, "CPU VDDCR_VDD 电压 (SVI3 TFN)", "0.965 V");
AddGadget(2, hwCpu, "CPU CCD1 (Tdie)", "49.4 °C");
AddGadget(3, hwCpu, "平均有效频率", "2,945.3 MHz");
AddGadget(4, hwCpu, "CPU 封装功率", "65.216 W");
AddGadget(5, hwCpu, "CPU 总使用率", "11.1 %");
var localized = new Dictionary<string, SensorReading>();
Expect(ExternalSensors.ReadHwInfo(gadget.Keys, key => gadget.GetValueOrDefault(key), localized) &&
       localized["cpu-voltage"].Value == 0.965 && localized["cpu-temperature"].Value == 49.4 &&
       localized["cpu-clock"].Value == 2945.3 && localized["cpu-package-power"].Value == 65.216 &&
       localized["cpu-load"].Value == 11.1, "Chinese HWiNFO CPU readings distinguish VDD from VRM temperature");

gadget.Clear();
AddGadget(0, "PresentMon [TslGame.exe]", "Framerate Displayed", "144.0 FPS");
AddGadget(1, "PresentMon [TslGame.exe]", "Framerate Presented", "213.5 FPS");
AddGadget(2, "RTSS", "Framerate", "60 FPS");
AddGadget(3, "Network: Ethernet", "Current DL Rate", "12.5 MB/s");
AddGadget(4, "Network: Ethernet", "Current UP Rate", "512 KB/s");
var fpsReadings = new Dictionary<string, SensorReading>();
Expect(ExternalSensors.ReadHwInfo(gadget.Keys, key => gadget.GetValueOrDefault(key), fpsReadings) &&
       fpsReadings["game-fps"].Value == 213.5 &&
       fpsReadings["game-fps"].Channel.Contains("TslGame.exe") &&
       fpsReadings["download"].Value == 12.5 * 1024 * 1024 &&
       fpsReadings["upload"].Value == 512 * 1024,
    "HWiNFO PresentMon presented FPS wins over displayed and RTSS, network rates convert to bytes");
gadget.Clear();
AddGadget(0, "PresentMon [TslGame.exe]", "Framerate Presented", "0 FPS");
var noGame = new Dictionary<string, SensorReading>();
Expect(!ExternalSensors.ReadHwInfo(gadget.Keys, key => gadget.GetValueOrDefault(key), noGame) &&
       !noGame.ContainsKey("game-fps"),
    "Zero HWiNFO FPS means no presenting game and stays missing");

gadget.Clear();
AddGadget(0, hwGpu, "GPU 核心使用率", "42 %");
AddGadget(1, hwGpu, "GPU 温度", "55 °C");
AddGadget(2, hwGpu, "GPU 频率", "2610 MHz");
AddGadget(3, hwGpu, "显存频率", "1312.7 MHz", "1312.625");
AddGadget(4, hwGpu, "GPU 功率", "180.5 W");
AddGadget(5, hwGpu, "GPU 核心电压", "1.025 V");
AddGadget(6, hwGpu, "分配显存", "7,987 MB");
AddGadget(7, hwGpu, "可用显存", "8,397 MB");
AddGadget(8, "DDR5 DIMM [#1]", "SPD Hub 温度", "41.0 °C");
var chineseGpu = new Dictionary<string, SensorReading>();
Expect(ExternalSensors.ReadHwInfo(gadget.Keys, key => gadget.GetValueOrDefault(key), chineseGpu) &&
       chineseGpu["gpu-load"].Value == 42 && chineseGpu["gpu-temperature"].Value == 55 &&
       chineseGpu["gpu-clock"].Value == 2610 && chineseGpu["gpu-memory-clock"].Value == 10501 &&
       chineseGpu["gpu-power"].Value == 180.5 && chineseGpu["gpu-voltage"].Value == 1.025 &&
       chineseGpu["gpu-vram-used"].Value == 7987L * 1024 * 1024 &&
       chineseGpu["gpu-vram-total"].Value == (7987L + 8397) * 1024 * 1024 &&
       !chineseGpu.ContainsKey("gpu-vram-available") &&
       chineseGpu["dimm-1-temperature"].Value == 41,
    "Chinese HWiNFO GPU and DIMM labels map to the same metrics as English labels");

gadget.Clear();
AddGadget(0, "PresentMon [dwm.exe]", "帧率 Presented (avg)", "112 FPS");
AddGadget(1, hwGpu, "GPU D3D 专用显存", "1,695 MB");
AddGadget(2, hwGpu, "可用显存", "14,375 MB");
AddGadget(4, "PresentMon [ChatGPT.exe]", "帧率 Presented (avg)", "25 FPS");
var partial = new Dictionary<string, SensorReading>();
ExternalSensors.ReadHwInfo(gadget.Keys, key => gadget.GetValueOrDefault(key), partial);
Expect(!partial.ContainsKey("gpu-vram-total") && !partial.ContainsKey("game-fps"),
    "Do not add D3D usage to available VRAM or display desktop FPS");
AddGadget(3, "PresentMon [TslGame.exe]", "帧率 Presented (avg)", "247.2 FPS");
ExternalSensors.ReadHwInfo(gadget.Keys, key => gadget.GetValueOrDefault(key), partial);
Expect(partial["game-fps"].Value == 247.2, "Chinese average presented FPS");
var sample = default(Sample) with { External = new(chineseGpu, true) };
var temperature = Metrics.Get("cpu-temperature");
Expect(temperature.Format(default) == "—" && Metrics.Number(temperature.Id, default) is null,
    "Missing data stays empty in numbers and charts");
Expect(Metrics.Number("gpu-voltage", sample) == 1.025, "Canvas chart uses the converted voltage");
var canvas = new CanvasLayout(480, 800, [new(WidgetKind.Line, 10, 10, 200, 140, "cpu-temperature")]);
Expect(CanvasLayout.Parse(canvas.ToJson(), 480, 800).Widgets[0].Metric == "cpu-temperature",
    "New sensor survives layout JSON round-trip");
Expect(!CanvasLayout.Parse(canvas.ToJson(), 480, 800).Widgets[0].ColorByValue,
    "Existing widgets retain fixed colors");
var coloredMeter = new CanvasWidget(WidgetKind.Meter, 20, 140, 416, 18, "gpu-load", ColorByValue: true);
var meterLayout = canvas with { Widgets = [coloredMeter] };
Expect(CanvasLayout.Parse(meterLayout.ToJson(), 480, 800).Widgets[0] == coloredMeter,
    "Pressure meter retains its type, sensor and color behavior after import");
const double gb = 1024 * 1024 * 1024;
var capacities = sample with { RamTotal = 32 * gb, GpuVramTotal = 16 * gb };
Expect(Metrics.Get("gpu-vram-total").Format(capacities) == "16 GB" &&
       Metrics.Get("memory-total").Format(capacities) == "32 GB" &&
       Metrics.Number("gpu-vram-total", capacities) == 16,
    "Capacity uses the requested GB label and keeps the chart quantity");
var vramSample = capacities with { GpuVramUsed = 8 * gb };
Expect(Metrics.Number("gpu-vram-percent", vramSample) == 50 &&
       Metrics.Number("gpu-vram-percent", vramSample with { GpuVramTotal = 0 }) is null &&
       Metrics.Get("gpu-vram-summary").Format(vramSample) == "8 / 16 GB",
    "VRAM usage tracks actual capacity and remains unavailable without a valid total");
Expect(Metrics.Get("game-fps").Format(default) == "—" &&
       Metrics.Get("game-fps").Format(sample with { GameFps = 144 }) == "144" &&
       Metrics.Number("game-fps", sample with { GameFps = 144 }) == 144,
    "FPS supports both canvas numbers and graphs and renders an empty state");
foreach (var template in new[] { CanvasTemplates.Portrait.Dark, CanvasTemplates.Portrait.Light })
{
    var legacy = template with { Widgets = template.Widgets[..^3] };
    Expect(template.Widgets[^2] is { Metric: "game-fps", X: > 300, Y: < 25 } &&
           CanvasTemplates.UpdateSavedPortrait(legacy) == template, "The original portrait template gains the FPS badge");
    legacy.Widgets[1] = legacy.Widgets[1] with { Text = "Custom title" };
    Expect(CanvasTemplates.UpdateSavedPortrait(legacy) == legacy, "Customized portraits retain their saved layout");
}

Console.WriteLine("HWiNFO and layout checks passed.");
if (args.Contains("--live"))
{
    var telemetry = new Telemetry();
    _ = telemetry.Read();
    Thread.Sleep(2100);
    var live = telemetry.Read();
    foreach (var metric in Metrics.All)
        Console.WriteLine($"{metric.Id} {metric.Format(live)}");
}
static void Expect(bool condition, string test)
{
    if (!condition)
        throw new InvalidOperationException(test);
}

void AddGadget(int index, string group, string label, string value, string? raw = null)
{
    gadget[$"Sensor{index}"] = group;
    gadget[$"Label{index}"] = label;
    gadget[$"Value{index}"] = value;
    if (raw is not null) gadget[$"ValueRaw{index}"] = raw;
}
