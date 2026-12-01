using IPhoneMirror.App.Interop;

namespace IPhoneMirror.App.Services.Android;

/// <summary>Forwards Android packets to an external native session.</summary>
internal sealed class NativeExternalSink(NativeCore core, NativeSessionHandle handle) : IExternalMediaSink
{
    private long _rejected;

    /// <summary>Packets the native session refused (for example a frame that
    /// failed to decode). The stream continues; the picture recovers at the
    /// next key frame.</summary>
    internal long Rejected => Interlocked.Read(ref _rejected);

    public void Push(uint kind, uint width, uint height, byte[] data, int length)
    {
        if (!core.TryPushExternalFrame(handle, kind, width, height, data, length) &&
            Interlocked.Increment(ref _rejected) is 1 or 100 or 1000)
            DiagnosticLogger.Info("android", "packet_rejected", ("kind", kind), ("total", Rejected));
    }
}
