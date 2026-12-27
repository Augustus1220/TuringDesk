// SPDX-License-Identifier: GPL-3.0-or-later

using System.IO.MemoryMappedFiles;
using System.Text;
using System.Text.Json;
using LibreHardwareMonitor.Hardware;
using TuringDesk.Desktop;

var readings = new Dictionary<string, SensorReading>();
using var json = JsonDocument.Parse("""
    {"Children": [
      {"Children": [
        {"SensorId":"/lpc/board/temperature/0","Text":"CPU Package","RawValue":99},
        {"SensorId":"/amdcpu/0/temperature/0","Text":"Core Average","RawValue":63},
        {"SensorId":"/amdcpu/0/temperature/1","Text":"Core (Tctl/Tdie)","RawValue":"46,9 °C"},
        {"SensorId":"/amdcpu/0/clock/0","Text":"Core #1","RawValue":"4842 MHz"},
        {"SensorId":"/amdcpu/0/clock/1","Text":"Cores (Average)","RawValue":4700},
        {"SensorId":"/amdcpu/0/voltage/0","Text":"Core (SVI2 TFN)","RawValue":"1.181 V"},
        {"SensorId":"/amdcpu/0/power/0","Text":"CPU Package","RawValue":55.5},
        {"SensorId":"/amdcpu/0/power/1","Text":"CPU Cores","RawValue":25},
        {"SensorId":"/gpu-nvidia/0/voltage/0","Text":"GPU Core","RawValue":null}
      ]}
    ]}
    """);
Expect(ExternalSensors.ReadLibre(json.RootElement, readings), "LibreHardwareMonitor payload detected");
Expect(readings.Count == 4, "Only valid hardware channels returned");
Expect(readings["cpu-temperature"].Value == 46.9, "Package temperature and localized decimal");
Expect(readings["cpu-clock"].Value == 4700, "Average clock preferred to an individual core");
Expect(readings["cpu-voltage"].Value == 1.181, "CPU core volts retained");
Expect(readings["cpu-package-power"].Value == 55.5, "CPU package power distinct from CPU cores");

var integratedCpu = new Dictionary<string, SensorReading>
{
    ["cpu-voltage"] = new(1.12, ExternalSensors.HwInfo, "SVI3")
};
DirectHardware.AddCpuReadings(
[
    (SensorType.Temperature, "Core (Tctl/Tdie)", 54.5f),
    (SensorType.Temperature, "Core Average", 62f),
    (SensorType.Clock, "Core #1", 4800f),
    (SensorType.Clock, "Cores (Average)", 4750f),
    (SensorType.Power, "CPU Cores", 35f),
    (SensorType.Power, "Package", 57f),
    (SensorType.Voltage, "Core #1 VID", 1.4f)
], integratedCpu);
Expect(integratedCpu["cpu-temperature"].Value == 54.5 && integratedCpu["cpu-clock"].Value == 4750 &&
       integratedCpu["cpu-package-power"].Value == 57 && integratedCpu["cpu-voltage"].Source == ExternalSensors.HwInfo,
    "Built-in CPU temperature, clock and package power are read directly; a real external voltage is retained");
var noVoltage = new Dictionary<string, SensorReading>();
DirectHardware.AddCpuReadings([(SensorType.Voltage, "Core #1 VID", 1.4f)], noVoltage);
Expect(!noVoltage.ContainsKey("cpu-voltage"), "CPU requested VID does not substitute for measured Vcore");

using var alternateLibre = JsonDocument.Parse("""
    {"Children":[
      {"SensorId":"/lpc/board/voltage/0","Text":"Vcore","Value":"1.100 V"},
      {"SensorId":"/amdcpu/0/voltage/0","Text":"CPU Core Voltage (SVI3 TFN)","Value":"1181 mV"},
      {"SensorId":"/amdcpu/0/voltage/1","Text":"Core VID","RawValue":1.325}
    ]}
    """);
var alternateReadings = new Dictionary<string, SensorReading>();
Expect(ExternalSensors.ReadLibre(alternateLibre.RootElement, alternateReadings) &&
       alternateReadings["cpu-voltage"] == new SensorReading(1.181, ExternalSensors.Libre, "CPU Core Voltage (SVI3 TFN)"),
    "Zen 4 telemetry in millivolts overrides motherboard Vcore and excludes VID");

using var dimmJson = JsonDocument.Parse("""
    {"Children": [
      {"HardwareId":"/memory/dimm/83","Children":[
        {"SensorId":"/memory/dimm/83/temperature/0","Text":"DIMM #83","RawValue":"43.5 °C"},
        {"SensorId":"/memory/dimm/83/temperature/4","Text":"Thermal Sensor High Limit","RawValue":95}
      ]},
      {"HardwareId":"/memory/dimm/81","Children":[
        {"SensorId":"/memory/dimm/81/temperature/0","Text":"DIMM #81","RawValue":41}
      ]}
    ]}
    """);
var dimmReadings = new Dictionary<string, SensorReading>();
Expect(ExternalSensors.ReadLibre(dimmJson.RootElement, dimmReadings) &&
       dimmReadings["dimm-1-temperature"].Value == 41 && dimmReadings["dimm-2-temperature"].Value == 43.5,
    "DIMM temperatures follow numeric slot order and exclude SPD thresholds");
using var partialDimm = JsonDocument.Parse("""
    {"Children": [
      {"HardwareId":"/memory/dimm/81"},
      {"HardwareId":"/memory/dimm/83","Children":[
        {"SensorId":"/memory/dimm/83/temperature/0","Text":"DIMM #83","RawValue":"43.5 °C"}
      ]}
    ]}
    """);
dimmReadings.Clear();
Expect(ExternalSensors.ReadLibre(partialDimm.RootElement, dimmReadings) &&
       !dimmReadings.ContainsKey("dimm-1-temperature") && dimmReadings["dimm-2-temperature"].Value == 43.5,
    "A DIMM with no reading keeps its own slot");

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

const int headerSize = 32;
const int entrySize = 1324;
const uint timestamp = 1780000000;
using var map = MemoryMappedFile.CreateNew(null, headerSize + 5 * entrySize);
using var view = map.CreateViewAccessor(0, headerSize + 5 * entrySize);
view.Write(0, 0x4D41484Du);
view.Write(4, 0x00020000u);
view.Write(8, (uint)headerSize);
view.Write(12, 5u);
view.Write(16, (uint)entrySize);
view.Write(20, timestamp);
WriteMsi(0, 0x40, 1, "Core voltage", "mV", 1000);
WriteMsi(1, 0x40, 0, "Core voltage", "mV", float.MaxValue);
WriteMsi(2, 0x40, 0, "Core voltage", "mV", 912);
WriteMsi(3, 0x80, uint.MaxValue, "CPU temperature", "°C", 75);
WriteMsi(4, 0x100, uint.MaxValue, "CPU power", "W", 62);
Expect(ExternalSensors.ReadAfterburner(view, readings, timestamp), "MAHM 2.0 payload detected");
Expect(readings["gpu-voltage"] == new SensorReading(0.912, ExternalSensors.Afterburner, "Core voltage"),
    "First graphics adapter and valid mV sample converted to V");
Expect(readings["cpu-temperature"].Value == 46.9, "LibreHardwareMonitor wins when sources overlap");
var afterburnerOnly = new Dictionary<string, SensorReading>();
Expect(ExternalSensors.ReadAfterburner(view, afterburnerOnly, timestamp) &&
       afterburnerOnly["cpu-package-power"].Value == 62, "Afterburner fills a missing CPU reading");
Expect(!ExternalSensors.ReadAfterburner(view, [], timestamp + 61), "Stale MAHM timestamp rejected");
view.Write(12, 6u);
Expect(!ExternalSensors.ReadAfterburner(view, [], timestamp), "Truncated MAHM entries rejected");
view.Write(0, 0xDEADu);
Expect(!ExternalSensors.ReadAfterburner(view, [], timestamp), "Deallocated MAHM view rejected");

var sample = default(Sample) with { External = new(readings, true, true) };
var temperature = Metrics.Get("cpu-temperature");
Expect(temperature.Format(default) == "—" && Metrics.Number(temperature.Id, default) is null,
    "Missing data stays empty in numbers and charts");
Expect(Metrics.Number("gpu-voltage", sample) == 0.912, "Canvas chart uses the converted voltage");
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
var fpsSamples = new PresentMonSamples();
const string fpsHeader = "Application,ProcessID,SwapChainAddress,Runtime,SyncInterval,PresentFlags,Dropped,TimeInSeconds,msInPresentAPI,msBetweenPresents,QPCTime";
fpsSamples.Add(fpsHeader, 0);
var clock = 10 * System.Diagnostics.Stopwatch.Frequency;
var tick = System.Diagnostics.Stopwatch.Frequency / 100;
fpsSamples.Add($"main.exe,200,0x0001,DXGI,0,0,0,1.0,0,10,{clock - tick}", clock);
fpsSamples.Add($"main.exe,200,0x0001,DXGI,0,0,0,1.025,0,25,{clock}", clock);
fpsSamples.Add($"main.exe,200,0x0002,DXGI,0,0,0,1.0,0,2,{clock}", clock);
fpsSamples.Add($"other.exe,100,0x0001,DXGI,0,0,0,1.0,0,1,{clock}", clock);
fpsSamples.Add($"main.exe,200,0x0001,DXGI,0,0,0,1.0,0,NaN,{clock}", clock);
var liveFrames = fpsSamples.Take(clock);
Expect(Math.Abs(liveFrames.Single(frame => frame.ProcessId == 200).Fps - 2000.0 / 35) < 0.001 &&
       liveFrames.Single(frame => frame.ProcessId == 100).Fps == 1000,
    "PresentMon averages the main swap chain separately for each process and ignores invalid frames");
Expect(fpsSamples.Take(clock).Count == 0, "PresentMon does not repeat the prior sampling window");
fpsSamples.Add($"main.exe,200,0x0001,DXGI,0,0,0,1.0,0,10,{clock}", clock);
Expect(fpsSamples.Take(clock + 6 * System.Diagnostics.Stopwatch.Frequency).Count == 0, "PresentMon discards stale frame timestamps");
fpsSamples.Add("malformed,row", clock);
Expect(fpsSamples.Take(clock).Count == 0, "PresentMon ignores incomplete CSV rows");
var game = new GameFramerate(200, "game.exe", 144, 288, true);
var desktop = new GameFramerate(100, "desktop.exe", 60, 120, false);
Expect(PresentMonFramerate.Select([game, desktop], 100, 0) == game &&
       PresentMonFramerate.Select([game], 0, 200) == game, "Background games retain real FPS when the monitoring window takes focus");
Expect(PresentMonFramerate.Select([desktop], 0, 200) is null, "An ended game does not get replaced by unselected desktop FPS");
var otherGame = new GameFramerate(300, "other.exe", 120, 240, true);
Expect(PresentMonFramerate.Select([game, otherGame], 300, 200) == otherGame,
    "Focusing another recognized game switches the FPS target");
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
Console.WriteLine("External sensor, PresentMon FPS and layout checks passed.");

if (args.Contains("--fps-live"))
{
    using var monitor = new PresentMonFramerate($"TuringDesk-FPS-Check-{Environment.ProcessId}");
    _ = monitor.Read();
    Thread.Sleep(3000);
    var result = monitor.Read();
    Console.WriteLine(result is null ? "No selected rendering process." :
        $"PresentMon: {result.ProcessName} {result.ProcessId} · {result.Fps:0.0} FPS ({result.FrameCount} frames)");
}

if (args.Contains("--cpu-live"))
{
    using var directCpu = new Telemetry();
    _ = directCpu.Read(preferHwInfo: true);
    Thread.Sleep(2200);
    var now = directCpu.Read(preferHwInfo: true);
    foreach (var id in new[] { "cpu-temperature", "cpu-clock", "cpu-package-power", "cpu-voltage", "game-fps" })
        Console.WriteLine(now.Sensor(id) is { } reading
            ? $"{id}: {Metrics.Get(id).Format(now)} · {reading.Source} · {reading.Channel}" : $"{id}: unavailable");
}

if (args.Contains("--live"))
{
    using var telemetry = new Telemetry();
    _ = telemetry.Read();
    Thread.Sleep(2200);
    var live = telemetry.Read();
    Console.WriteLine($"Windows CPU: {Metrics.Get("cpu-load").Format(live)}, RAM: {Metrics.Get("memory-used").Format(live)}");
    Console.WriteLine($"NVIDIA NVML: {Metrics.Get("gpu-temperature").Format(live)}, {Metrics.Get("gpu-power").Format(live)}");
    Console.WriteLine($"PresentMon foreground FPS: {Metrics.Get("game-fps").Format(live)}");
    Console.WriteLine($"LibreHardwareMonitor: {live.External?.LibreConnected}, MSI Afterburner: {live.External?.AfterburnerConnected}");
    foreach (var id in new[] { "cpu-voltage", "dimm-1-temperature", "dimm-2-temperature" })
        Console.WriteLine($"{id}: {Metrics.Get(id).Format(live)} · {live.Sensor(id)?.Source ?? "unavailable"}");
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

void WriteMsi(int index, uint source, uint gpu, string name, string unit, float value)
{
    var offset = headerSize + index * entrySize;
    var nameBytes = Encoding.Latin1.GetBytes(name);
    var unitBytes = Encoding.Latin1.GetBytes(unit);
    view.WriteArray(offset, nameBytes, 0, nameBytes.Length);
    view.WriteArray(offset + 260, unitBytes, 0, unitBytes.Length);
    view.Write(offset + 1300, value);
    view.Write(offset + 1316, gpu);
    view.Write(offset + 1320, source);
}
