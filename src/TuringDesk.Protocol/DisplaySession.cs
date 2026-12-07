// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using System.Runtime.Versioning;

namespace TuringDesk.Protocol;

/// <summary>Restores panel settings after a disconnect and sends only changed pixels.</summary>
/// <remarks>Call from one serial worker. This class does not start background threads.</remarks>
public sealed class DisplaySession : IDisposable
{
    private static readonly TimeSpan IdleCheckInterval = TimeSpan.FromSeconds(5);
    private readonly Func<CancellationToken, IDisplayConnection> connect;
    private IDisplayConnection? device;
    private byte[]? previousFrame;
    private bool hasPreviousFrame;
    private bool disposed;
    private long lastContact;
    private PanelOrientation? appliedOrientation;
    private int? appliedBrightness;
    private PanelOrientation orientation;
    private int brightness = 20;

    [SupportedOSPlatform("windows")]
    public DisplaySession() : this(token => TuringPanel.Connect(cancellationToken: token)) { }

    internal DisplaySession(Func<CancellationToken, IDisplayConnection> connect) => this.connect = connect;

    public (int Width, int Height) FrameSize => FrameEncoder.Size(orientation);
    public string? ConnectedPort => device?.PortName;

    /// <summary>Set preferences to apply on the next frame and after reconnecting.</summary>
    public void Configure(PanelOrientation orientation, int brightness)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        _ = FrameEncoder.Size(orientation);
        ArgumentOutOfRangeException.ThrowIfLessThan(brightness, 0);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(brightness, 100);
        this.orientation = orientation;
        this.brightness = brightness;
    }

    /// <summary>Send the latest frame. An established connection gets one reconnect attempt on I/O failure.</summary>
    public void Present(ReadOnlySpan<byte> frame, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (frame.Length != FrameEncoder.FrameBytes)
            throw new ArgumentException("Expected one tightly packed BGRA32 frame.", nameof(frame));

        var retry = device is not null;
        try
        {
            SendOnce(frame, cancellationToken);
        }
        catch (Exception error) when (error is IOException or TimeoutException)
        {
            DisconnectAfterFault();
            if (!retry)
                throw;
            try
            {
                SendOnce(frame, cancellationToken);
            }
            catch
            {
                DisconnectAfterFault();
                throw;
            }
        }
    }

    /// <summary>Turn off the current panel. Stop submitting frames until the user wants to wake it again.</summary>
    public void PowerOff()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        try
        {
            device?.PowerOff();
        }
        finally
        {
            Disconnect();
        }
    }

    public void Dispose()
    {
        disposed = true;
        Disconnect();
    }

    private void SendOnce(ReadOnlySpan<byte> frame, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (device is null)
        {
            device = connect(cancellationToken);
            device.PrepareDisplay();
        }

        if (appliedOrientation != orientation)
        {
            device.SetOrientation(orientation);
            appliedOrientation = orientation;
            hasPreviousFrame = false;
        }
        if (appliedBrightness != brightness)
        {
            device.SetBrightness(brightness);
            appliedBrightness = brightness;
        }

        previousFrame ??= new byte[FrameEncoder.FrameBytes];
        if (!hasPreviousFrame)
        {
            device.Present(frame);
        }
        else
        {
            var dirty = FrameEncoder.ChangedRegion(frame, previousFrame, FrameSize.Width);
            if (dirty.IsEmpty)
            {
                if (Stopwatch.GetElapsedTime(lastContact) >= IdleCheckInterval)
                {
                    device.CheckStatus();
                    lastContact = Stopwatch.GetTimestamp();
                }
                return;
            }
            if (FrameEncoder.PreferRegion(dirty, orientation, device.RegionPixelBytes))
                device.PresentRegion(frame, dirty);
            else
                device.Present(frame);
        }

        frame.CopyTo(previousFrame);
        hasPreviousFrame = true;
        lastContact = Stopwatch.GetTimestamp();
    }

    private void Disconnect()
    {
        var stale = device;
        device = null;
        hasPreviousFrame = false;
        appliedOrientation = null;
        appliedBrightness = null;
        stale?.Dispose();
    }

    private void DisconnectAfterFault()
    {
        try
        {
            Disconnect();
        }
        catch (Exception error) when (error is IOException or TimeoutException)
        {
            // The USB endpoint may already be gone. The failed handle has been detached.
        }
    }
}

internal interface IDisplayConnection : IDisposable
{
    string PortName { get; }
    int RegionPixelBytes { get; }
    void PrepareDisplay();
    void SetOrientation(PanelOrientation orientation);
    void SetBrightness(int brightness);
    void Present(ReadOnlySpan<byte> frame);
    void PresentRegion(ReadOnlySpan<byte> frame, FrameRegion region);
    void CheckStatus();
    void PowerOff();
}
