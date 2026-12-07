// SPDX-License-Identifier: GPL-3.0-or-later
// Adapted from the Rev C frame protocol in turing-smart-screen-python.
// See NOTICE.md for authors and the exact upstream revision.

namespace TuringDesk.Protocol;

using System.Buffers.Binary;
using System.Runtime.InteropServices;

public enum PanelOrientation
{
    Portrait,
    ReversePortrait,
    Landscape,
    ReverseLandscape
}

internal readonly record struct FrameRegion(int X, int Y, int Width, int Height)
{
    public bool IsEmpty => Width == 0 || Height == 0;
}

internal static class FrameEncoder
{
    private const int WireWidth = 800;
    private const int WireHeight = 480;
    private const int PixelBytes = 4;
    private const int PayloadBlock = 249;
    private const int PacketBlock = 250;
    private const int RowHeaderBytes = 5;
    public const int FrameBytes = WireWidth * WireHeight * PixelBytes;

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
            var (sx, sy) = SourcePixel(x, y, width, height, orientation);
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

    internal static FrameRegion ChangedRegion(ReadOnlySpan<byte> current, ReadOnlySpan<byte> previous, int width)
    {
        var next = MemoryMarshal.Cast<byte, uint>(current);
        var last = MemoryMarshal.Cast<byte, uint>(previous);
        var height = next.Length / width;
        var left = width;
        var right = -1;
        var top = height;
        var bottom = -1;
        for (var y = 0; y < height; y++)
        {
            var row = next.Slice(y * width, width);
            var oldRow = last.Slice(y * width, width);
            if (row.SequenceEqual(oldRow))
                continue;
            top = Math.Min(top, y);
            bottom = y;
            for (var x = 0; x < left; x++)
            {
                if (row[x] != oldRow[x])
                {
                    left = x;
                    break;
                }
            }
            for (var x = width - 1; x > right; x--)
            {
                if (row[x] != oldRow[x])
                {
                    right = x;
                    break;
                }
            }
        }
        return right < 0 ? default : new(left, top, right - left + 1, bottom - top + 1);
    }

    internal static bool PreferRegion(FrameRegion region, PanelOrientation orientation, int pixelBytes)
    {
        var wireRegion = WireRegion(region, orientation);
        var raw = wireRegion.Height * (RowHeaderBytes + wireRegion.Width * pixelBytes);
        // Two command packets for a region, four for a full frame.
        return RegionPacketSize(raw) + 2 * PacketBlock <
               RoundToPacket(FrameBytes + (FrameBytes - 1) / PayloadBlock) + 4 * PacketBlock;
    }

    internal static (byte[] Header, byte[] Payload) PartialFrame(
        ReadOnlySpan<byte> frame, FrameRegion region, PanelOrientation orientation, int pixelBytes, uint sequence)
    {
        var (width, height) = Size(orientation);
        var wire = WireRegion(region, orientation);
        var rawLength = wire.Height * (RowHeaderBytes + wire.Width * pixelBytes);
        var header = new byte[14];
        header[0] = 0xcc;
        header[1] = 0xef;
        header[2] = 0x69;
        WriteUInt24(header.AsSpan(4), rawLength + 2);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(10), sequence);

        var payload = new byte[RegionPacketSize(rawLength)];
        var index = 0;
        var pad = rawLength > PacketBlock;
        void Append(byte value)
        {
            if (pad && index % PacketBlock == PayloadBlock)
                index++;
            payload[index++] = value;
        }

        for (var y = wire.Y; y < wire.Y + wire.Height; y++)
        {
            var address = y * WireWidth + wire.X;
            Append((byte)(address >> 16));
            Append((byte)(address >> 8));
            Append((byte)address);
            Append((byte)(wire.Width >> 8));
            Append((byte)wire.Width);
            for (var x = wire.X; x < wire.X + wire.Width; x++)
            {
                var (sx, sy) = SourcePixel(x, y, width, height, orientation);
                var offset = (sy * width + sx) * PixelBytes;
                for (var i = 0; i < pixelBytes; i++)
                    Append(frame[offset + i]);
            }
        }
        // The end marker follows the last data byte, independently of the data block boundaries.
        payload[index++] = 0xef;
        payload[index] = 0x69;
        return (Packet(header), payload);
    }

    private static FrameRegion WireRegion(FrameRegion source, PanelOrientation orientation)
    {
        var (width, height) = Size(orientation);
        var (x, y, w, h) = source;
        return orientation switch
        {
            PanelOrientation.Portrait => new(y, width - x - w, h, w),
            PanelOrientation.ReversePortrait => new(height - y - h, x, h, w),
            PanelOrientation.Landscape => source,
            PanelOrientation.ReverseLandscape => new(width - x - w, height - y - h, w, h),
            _ => throw new ArgumentOutOfRangeException(nameof(orientation))
        };
    }

    private static (int X, int Y) SourcePixel(int x, int y, int width, int height, PanelOrientation orientation)
        => orientation switch
        {
            PanelOrientation.Portrait => (width - 1 - y, x),
            PanelOrientation.ReversePortrait => (y, height - 1 - x),
            PanelOrientation.Landscape => (x, y),
            PanelOrientation.ReverseLandscape => (width - 1 - x, height - 1 - y),
            _ => throw new ArgumentOutOfRangeException(nameof(orientation))
        };

    private static void WriteUInt24(Span<byte> target, int value)
    {
        target[0] = (byte)(value >> 16);
        target[1] = (byte)(value >> 8);
        target[2] = (byte)value;
    }

    private static int RegionPacketSize(int raw)
        => RoundToPacket(raw + (raw > PacketBlock ? (raw - 1) / PayloadBlock : 0) + 2);

    private static int RoundToPacket(int length) => (length + PacketBlock - 1) / PacketBlock * PacketBlock;
}
