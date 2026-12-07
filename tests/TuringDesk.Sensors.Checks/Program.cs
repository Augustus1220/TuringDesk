// SPDX-License-Identifier: GPL-3.0-or-later

using System.IO.MemoryMappedFiles;
using System.Text;
using System.Text.Json;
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
Console.WriteLine("External sensor and layout checks passed.");

if (args.Contains("--live"))
{
    using var telemetry = new Telemetry();
    _ = telemetry.Read();
    Thread.Sleep(200);
    var live = telemetry.Read();
    Console.WriteLine($"Windows CPU: {Metrics.Get("cpu-load").Format(live)}, RAM: {Metrics.Get("memory-used").Format(live)}");
    Console.WriteLine($"NVIDIA NVML: {Metrics.Get("gpu-temperature").Format(live)}, {Metrics.Get("gpu-power").Format(live)}");
    Console.WriteLine($"LibreHardwareMonitor: {live.External?.LibreConnected}, MSI Afterburner: {live.External?.AfterburnerConnected}");
    foreach (var id in new[] { "cpu-voltage", "dimm-1-temperature", "dimm-2-temperature" })
        Console.WriteLine($"{id}: {Metrics.Get(id).Format(live)} · {live.Sensor(id)?.Source ?? "unavailable"}");
}

static void Expect(bool condition, string test)
{
    if (!condition)
        throw new InvalidOperationException(test);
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
