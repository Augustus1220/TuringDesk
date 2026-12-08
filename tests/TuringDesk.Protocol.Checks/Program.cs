// SPDX-License-Identifier: GPL-3.0-or-later

using System.Security.Cryptography;
using TuringDesk.Protocol;

CheckRegionPackets();
CheckSessionRecovery();
CheckPowerOff();
Console.WriteLine("PASS: upstream packet fixtures, changed pixels, settings replay, limited retries, and panel shutdown.");

if (args.Contains("--hardware", StringComparer.Ordinal) && OperatingSystem.IsWindows())
{
    using (var panel = TuringPanel.Connect())
        Console.WriteLine($"PASS: handshake on {panel.PortName}, {panel.DeviceId}");

    using var session = new DisplaySession();
    session.Configure(PanelOrientation.Portrait, 20);
    var bgra = CreateFrame(480, 800);
    session.Present(bgra);
    Console.WriteLine($"PASS: full frame on {session.ConnectedPort}");
    bgra.AsSpan(((31 * 480 + 17) * 4), 4).Fill(255);
    session.Present(bgra);
    Console.WriteLine("PASS: single-pixel refresh acknowledged");
    session.PowerOff();
    Thread.Sleep(1000);
    session.Present(bgra);
    Console.WriteLine($"PASS: wake and full refresh on {session.ConnectedPort}");
}

static void CheckRegionPackets()
{
    // Captured from the attributed upstream encoder at the revision in NOTICE.md.
    string[] expected =
    [
        "354f7a7635a19f89396a86732d5e3125abb3c407635c0736f6433deed941cf68",
        "a6b2d6ce11fb80ef8cf158c7d3ea65ff9f4f11647e46ea77b41f6c68830370bc",
        "790b195b3a3a8041a34e854def11330dd079594482a99577a45e9573d7d83577",
        "0bbb94bdda345513cfb9a10462ed6b39522751f4ed63aebbe3c1fcf1d0ad6063",
        "ff8ef538331179dc51169a8ed012f3abef34b8a3cf12c36399881032035d3234",
        "589023e2b455fc8269a7185667bd4cf21338a0c09e099ac34511c580033cd41c",
        "c72deb34a63e9574d7f4624cd74d20634f9de37873230e019ac4e961bba13789",
        "ced8d34dab9f8b825f089217a69d5abc11ad455061db81af3970e19f0d88dc17",
    ];
    var fixture = 0;
    foreach (var orientation in Enum.GetValues<PanelOrientation>())
    {
        var (width, height) = FrameEncoder.Size(orientation);
        var frame = CreateFrame(width, height);
        foreach (var pixelBytes in new[] { 3, 4 })
        {
            var (header, payload) = FrameEncoder.PartialFrame(frame, new(17, 31, 81, 25),
                orientation, pixelBytes, sequence: 42);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            hash.AppendData(header);
            hash.AppendData(payload);
            var actual = Convert.ToHexStringLower(hash.GetHashAndReset());
            Require(actual == expected[fixture++], $"Upstream packet mismatch for {orientation}, {pixelBytes} bytes/pixel.");
        }
    }
}

static void CheckSessionRecovery()
{
    var original = new FakeDisplay("COM4");
    var recovered = new FakeDisplay("COM9");
    var connections = 0;
    using var session = new DisplaySession(_ => ++connections switch
    {
        1 => original,
        2 => recovered,
        _ => throw new IOException("No device"),
    });
    session.Configure(PanelOrientation.ReversePortrait, 37);
    var frame = new byte[FrameEncoder.FrameBytes];
    session.Present(frame);
    session.Present(frame);
    Require(original.FullFrames == 1 && original.Regions == 0, "An unchanged frame must not be sent.");

    frame[(799 * 480 + 479) * 4] = 255;
    session.Present(frame);
    Require(original.LastRegion == new FrameRegion(479, 799, 1, 1), "The changed edge pixel must be sent.");

    original.FailWrites = true;
    frame[0] = 127;
    session.Present(frame);
    Require(original.Closed && connections == 2, "The failed handle must close and reconnect once.");
    Require(recovered.Orientation == PanelOrientation.ReversePortrait &&
            recovered.Brightness == 37 && recovered.FullFrames == 1 && session.ConnectedPort == "COM9",
        "Reconnect must restore settings and send a complete frame.");

    session.Configure(PanelOrientation.Landscape, 42);
    session.Present(frame);
    Require(recovered.FullFrames == 2 && recovered.Brightness == 42, "Rotation must invalidate the frame cache.");
    recovered.FailWrites = true;
    frame[0] = 63;
    try
    {
        session.Present(frame);
        throw new InvalidOperationException("Expected reconnect to fail.");
    }
    catch (IOException)
    {
        Require(connections == 3 && session.ConnectedPort is null, "The reconnect retry must be bounded.");
    }
}

static void CheckPowerOff()
{
    var panel = new FakeDisplay("COM4");
    var connections = 0;
    using var session = new DisplaySession(_ =>
    {
        connections++;
        return panel;
    });
    session.PowerOff();
    Require(connections == 0, "Powering off a disconnected panel must not wake it.");

    session.Present(new byte[FrameEncoder.FrameBytes]);
    session.PowerOff();
    session.PowerOff();
    Require(connections == 1 && panel.PowerOffs == 1 && panel.Closed && session.ConnectedPort is null,
        "Power off must send one shutdown command and release the serial connection.");
}

static byte[] CreateFrame(int width, int height)
{
    var frame = new byte[width * height * 4];
    for (var y = 0; y < height; y++)
    for (var x = 0; x < width; x++)
    {
        var offset = (y * width + x) * 4;
        frame[offset] = (byte)(x + 2 * y);
        frame[offset + 1] = (byte)(x ^ y);
        frame[offset + 2] = (byte)(3 * x + y);
        frame[offset + 3] = (byte)(x + y);
    }
    return frame;
}

static void Require(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}

sealed class FakeDisplay(string portName) : IDisplayConnection
{
    public string PortName => portName;
    public int RegionPixelBytes => 3;
    public PanelOrientation Orientation { get; private set; }
    public int Brightness { get; private set; }
    public int FullFrames { get; private set; }
    public int Regions { get; private set; }
    public FrameRegion LastRegion { get; private set; }
    public bool FailWrites { get; set; }
    public bool Closed { get; private set; }
    public int PowerOffs { get; private set; }
    public void PrepareDisplay() { }
    public void SetOrientation(PanelOrientation orientation) => Orientation = orientation;
    public void SetBrightness(int brightness) => Brightness = brightness;
    public void Present(ReadOnlySpan<byte> frame) { CheckStatus(); FullFrames++; }
    public void PresentRegion(ReadOnlySpan<byte> frame, FrameRegion region)
    {
        CheckStatus();
        LastRegion = region;
        Regions++;
    }
    public void CheckStatus()
    {
        if (FailWrites)
            throw new IOException("Simulated disconnect");
    }
    public void PowerOff()
    {
        PowerOffs++;
        Dispose();
    }
    public void Dispose()
    {
        Closed = true;
        if (FailWrites)
            throw new IOException("Simulated failure while closing a detached USB endpoint");
    }
}
