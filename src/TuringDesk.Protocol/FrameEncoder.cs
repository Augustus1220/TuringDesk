// SPDX-License-Identifier: GPL-3.0-or-later
// Adapted from the Rev C frame protocol in turing-smart-screen-python.
// See NOTICE.md for authors and the exact upstream revision.

namespace TuringDesk.Protocol;

public enum PanelOrientation
{
    Portrait,
    ReversePortrait,
    Landscape,
    ReverseLandscape
}

internal static class FrameEncoder
{
    private const int WireWidth = 800;
    private const int WireHeight = 480;
    private const int PixelBytes = 4;
    private const int PayloadBlock = 249;
    private const int PacketBlock = 250;

    public static (int Width, int Height) Size(PanelOrientation orientation) => orientation switch
    {
        PanelOrientation.Portrait or PanelOrientation.ReversePortrait => (WireHeight, WireWidth),
        PanelOrientation.Landscape or PanelOrientation.ReverseLandscape => (WireWidth, WireHeight),
        _ => throw new ArgumentOutOfRangeException(nameof(orientation))
    };

    public static byte[] Packet(ReadOnlySpan<byte> data, byte pad = 0)
    {
        var packet = new byte[RoundToPacket(data.Length)];
        data.CopyTo(packet);
        if (pad != 0)
            packet.AsSpan(data.Length).Fill(pad);
        return packet;
    }

    public static byte[] FullFrame(ReadOnlySpan<byte> bgra, PanelOrientation orientation)
    {
        var (width, height) = Size(orientation);
        var rawSize = width * height * PixelBytes;
        if (bgra.Length != rawSize)
            throw new ArgumentException($"Expected {rawSize} bytes for a {width}×{height} BGRA frame.", nameof(bgra));

        // Keep rotation and packet framing in one pass, without a second full-frame image.
        var wire = new byte[RoundToPacket(rawSize + (rawSize - 1) / PayloadBlock)];
        var destination = 0;
        for (var y = 0; y < WireHeight; y++)
        for (var x = 0; x < WireWidth; x++)
        {
            var (sx, sy) = orientation switch
            {
                PanelOrientation.Portrait => (width - 1 - y, x),
                PanelOrientation.ReversePortrait => (y, height - 1 - x),
                PanelOrientation.Landscape => (x, y),
                PanelOrientation.ReverseLandscape => (width - 1 - x, height - 1 - y),
                _ => throw new ArgumentOutOfRangeException(nameof(orientation))
            };
            var pixel = bgra.Slice((sy * width + sx) * PixelBytes, PixelBytes);
            foreach (var component in pixel)
            {
                if (destination % PacketBlock == PayloadBlock)
                    destination++; // Insert a zero between every 249 data bytes.
                wire[destination++] = component;
            }
        }
        return wire;
    }

    private static int RoundToPacket(int length) => (length + PacketBlock - 1) / PacketBlock * PacketBlock;
}
