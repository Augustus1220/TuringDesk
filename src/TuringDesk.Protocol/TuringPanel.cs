// SPDX-License-Identifier: GPL-3.0-or-later
// Adapted from the Rev C driver in turing-smart-screen-python.
// See NOTICE.md for authors and the exact upstream revision.

using System.Diagnostics;
using System.IO.Ports;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32;

namespace TuringDesk.Protocol;

/// <summary>A single-owner connection to the TURZX revision C, 5-inch panel.</summary>
/// <remarks>Run calls in order on a dedicated worker. Wake and writes use bounded blocking I/O.</remarks>
[SupportedOSPlatform("windows")]
public sealed class TuringPanel : IDisplayConnection
{
    private const string ActiveUsbId = "VID_1D6B&PID_0106&MI_00";
    private const string WakeUsbId = "VID_1A86&PID_CA21";
    private const string WakeInstance = "CT21INCH";
    private const int StatusSize = 1024;
    private readonly SerialPort serial;
    private readonly byte[] status = new byte[StatusSize];
    private PanelOrientation orientation;
    private uint regionSequence;

    private TuringPanel(SerialPort serial, string deviceId)
    {
        this.serial = serial;
        DeviceId = deviceId;
        var version = deviceId.AsSpan(deviceId.LastIndexOf('.') + 1);
        RomVersion = int.TryParse(version, out var rom) && rom is >= 80 and <= 100 ? rom : 87;
    }

    public string DeviceId { get; }
    public string PortName => serial.PortName;
    public (int Width, int Height) FrameSize => FrameEncoder.Size(orientation);
    public int RomVersion { get; }
    int IDisplayConnection.RegionPixelBytes => RomVersion > 88 ? 4 : 3;

    /// <summary>Discover and optionally wake this panel. Connecting does not change brightness or draw a frame.</summary>
    public static TuringPanel Connect(bool wake = true, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var portName = FindPort(ActiveUsbId);
        if (portName is null && wake)
            portName = Wake(cancellationToken);
        if (portName is null)
            throw new IOException("No awake TURZX 5-inch serial endpoint was found.");

        var port = CreatePort(portName);
        try
        {
            try
            {
                port.Open();
            }
            catch (UnauthorizedAccessException exception)
            {
                throw new IOException($"Cannot open {portName}. Close any other app using the display.", exception);
            }
            var response = new byte[23];
            for (var attempt = 0; attempt < 4; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                port.DiscardInBuffer();
                Write(port, [0x01, 0xef, 0x69, 0, 0, 0, 0x01, 0, 0, 0, 0xc5, 0xd3]);
                var length = ReadUpTo(port, response);
                var id = Encoding.ASCII.GetString(response, 0, length).TrimEnd('\0', '\r', '\n');
                if (id.StartsWith("chs_5inch.", StringComparison.Ordinal) && length == response.Length)
                    return new TuringPanel(port, id);
                if (id.StartsWith("chs_", StringComparison.Ordinal) &&
                    !id.StartsWith("chs_5inch.", StringComparison.Ordinal))
                    throw new NotSupportedException($"Unsupported TURZX panel: {id}");
                cancellationToken.WaitHandle.WaitOne(500);
            }
            throw new IOException("The panel did not return a valid 5-inch device ID.");
        }
        catch
        {
            port.Dispose();
            throw;
        }
    }

    /// <summary>Switch from built-in media to live frame display.</summary>
    public void PrepareDisplay() => StopMedia();

    public void SetBrightness(int percent)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(percent, 0);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(percent, 100);
        Write(serial, [0x7b, 0xef, 0x69, 0, 0, 0, 0x01, 0, 0, 0, (byte)(percent * 255 / 100)]);
    }

    public void SetOrientation(PanelOrientation value)
    {
        _ = FrameEncoder.Size(value);
        // Rev C orientation is applied when packing pixels. Keep firmware flip disabled.
        Write(serial, [0x7d, 0xef, 0x69, 0, 0, 0, 0x05, 0, 0, 0, 0x2d, 0, 0, 0, 0]);
        orientation = value;
    }

    /// <summary>Send a tightly packed BGRA32 frame matching <see cref="FrameSize"/>.</summary>
    public void Present(ReadOnlySpan<byte> bgra)
    {
        var wire = FrameEncoder.FullFrame(bgra, orientation);
        Write(serial, [0x86, 0xef, 0x69, 0, 0, 0, 0x01]);
        Write(serial, [0x2c], 0x2c);
        Write(serial, [0xc8, 0xef, 0x69, 0, 0x17, 0x70, 0x0e, 0x10]);
        serial.Write(wire, 0, wire.Length);
        _ = ReadUpTo(serial, status);
        CheckStatus();
    }

    void IDisplayConnection.PresentRegion(ReadOnlySpan<byte> bgra, FrameRegion region)
    {
        var pixelBytes = ((IDisplayConnection)this).RegionPixelBytes;
        var (header, payload) = FrameEncoder.PartialFrame(bgra, region, orientation, pixelBytes, regionSequence);
        serial.Write(header, 0, header.Length);
        serial.Write(payload, 0, payload.Length);
        CheckStatus();
        regionSequence++;
    }

    void IDisplayConnection.CheckStatus() => CheckStatus();

    private void CheckStatus()
    {
        Write(serial, [0xcf, 0xef, 0x69, 0, 0, 0, 0x01]);
        if (ReadUpTo(serial, status) == 0)
            throw new IOException("The panel did not return a frame status.");
    }

    /// <summary>Power the panel off and release the working COM port. Reconnect to wake it again.</summary>
    public void PowerOff()
    {
        try
        {
            StopMedia();
            Write(serial, [0x83, 0xef, 0x69, 0, 0, 0, 0x01]);
        }
        finally
        {
            Dispose();
        }
    }

    public void Dispose() => serial.Dispose();

    private void StopMedia()
    {
        Write(serial, [0x79, 0xef, 0x69, 0, 0, 0, 0x01]);
        Write(serial, [0x96, 0xef, 0x69, 0, 0, 0, 0x01]);
        _ = ReadUpTo(serial, status);
    }

    private static string? Wake(CancellationToken cancellationToken)
    {
        var wakePort = FindPort(WakeUsbId, WakeInstance);
        if (wakePort is null)
            return null;
        for (var attempt = 0; attempt < 15; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var trigger = CreatePort(wakePort);
                trigger.Open();
            }
            catch (IOException)
            {
                // The dormant endpoint can disappear before the active one enumerates.
            }
            cancellationToken.WaitHandle.WaitOne(1000);
            cancellationToken.ThrowIfCancellationRequested();
            var active = FindPort(ActiveUsbId);
            if (active is not null)
                return active;
        }
        throw new IOException("The TURZX 5-inch panel did not wake within 15 seconds.");
    }

    private static SerialPort CreatePort(string name) => new(name, 115200, Parity.None, 8, StopBits.One)
    {
        Handshake = Handshake.RequestToSend,
        ReadTimeout = 1000,
        WriteTimeout = 3000,
        DtrEnable = true
    };

    private static string? FindPort(string usbId, string? expectedInstance = null)
    {
        var present = SerialPort.GetPortNames().ToHashSet(StringComparer.OrdinalIgnoreCase);
        using var device = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\USB\{usbId}");
        if (device is null)
            return null;
        foreach (var instance in device.GetSubKeyNames())
        {
            if (expectedInstance is not null && !instance.Equals(expectedInstance, StringComparison.OrdinalIgnoreCase))
                continue;
            using var parameters = device.OpenSubKey($@"{instance}\Device Parameters");
            if (parameters?.GetValue("PortName") is string port && present.Contains(port))
                return port;
        }
        return null;
    }

    private static void Write(SerialPort port, ReadOnlySpan<byte> command, byte padding = 0)
    {
        var packet = FrameEncoder.Packet(command, padding);
        port.Write(packet, 0, packet.Length);
    }

    private static int ReadUpTo(SerialPort port, byte[] buffer)
    {
        var stopwatch = Stopwatch.StartNew();
        var length = 0;
        try
        {
            while (length < buffer.Length && stopwatch.ElapsedMilliseconds < 1000)
                length += port.Read(buffer, length, buffer.Length - length);
        }
        catch (TimeoutException)
        {
            // Firmware may return fewer bytes than the protocol's maximum status size.
        }
        return length;
    }
}
