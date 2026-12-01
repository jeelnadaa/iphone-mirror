using System.IO;

namespace IPhoneMirror.App.Services.Android;

/// <summary>
/// Owns one running scrcpy server for an Android device and pumps its video
/// and audio sockets into an external native session. Same lifecycle contract
/// as CoreDeviceCaptureFeed: await <see cref="FirstFrame"/> after starting,
/// observe <see cref="Completion"/> for disconnects, and dispose to stop.
/// </summary>
internal sealed class AndroidCaptureFeed : IAsyncDisposable
{
    private readonly ScrcpyServerSession _server;
    private readonly CancellationTokenSource _stop = new();
    private readonly TaskCompletionSource _firstFrame = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CountingSink _sink;
    private int _disposed;

    private AndroidCaptureFeed(ScrcpyServerSession server, IExternalMediaSink sink)
    {
        _server = server;
        _sink = new CountingSink(sink, _firstFrame);
        var video = Task.Run(() => ScrcpyStreamReader.PumpVideoAsync(server.Video, _sink,
            (width, height) => { Width = width; Height = height; }, _stop.Token));
        var audio = server.Audio is null ? Task.FromResult(false) :
            Task.Run(() => ScrcpyStreamReader.PumpAudioAsync(server.Audio, _sink, _stop.Token));
        Completion = ObserveAsync(video, audio);
    }

    internal string DeviceName => _server.DeviceName;
    internal uint Width { get; private set; }
    internal uint Height { get; private set; }
    internal long Frames => _sink.Frames;
    /// <summary>False when the device sends no audio (Android 10 or older, or capture refused).</summary>
    internal bool? HasAudio { get; private set; }
    internal string? Error { get; private set; }
    internal Task FirstFrame => _firstFrame.Task;
    internal Task Completion { get; }
    internal Stream? Control => _server.Control;

    internal static async Task<AndroidCaptureFeed> StartAsync(AdbClient adb, string serial, string serverJar,
        ScrcpyOptions options, IExternalMediaSink sink, CancellationToken cancellationToken)
    {
        var server = await ScrcpyServerSession.StartAsync(adb, serial, serverJar, options, cancellationToken)
            .ConfigureAwait(false);
        return new AndroidCaptureFeed(server, sink);
    }

    private async Task ObserveAsync(Task<long> video, Task<bool> audio)
    {
        try
        {
            // Audio ending (or being unavailable) never stops video.
            _ = audio.ContinueWith(task => HasAudio = task.IsCompletedSuccessfully && task.Result,
                TaskScheduler.Default);
            await video.ConfigureAwait(false);
            if (!_stop.IsCancellationRequested) Error = "DeviceDisconnected";
        }
        catch (Exception error) when (error is IOException or InvalidDataException or
            OperationCanceledException or ObjectDisposedException)
        {
            if (!_stop.IsCancellationRequested) Error = error.GetType().Name + ": " + error.Message;
        }
        finally
        {
            _firstFrame.TrySetException(new IOException(Error ?? "Android stream stopped."));
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _stop.Cancel();
        // Closing the sockets stops the server and unblocks the readers.
        await _server.DisposeAsync().ConfigureAwait(false);
        try { await Completion.ConfigureAwait(false); } catch (Exception) { }
        _stop.Dispose();
    }

    private sealed class CountingSink(IExternalMediaSink inner, TaskCompletionSource firstFrame)
        : IExternalMediaSink
    {
        private long _frames;
        internal long Frames => Interlocked.Read(ref _frames);

        public void Push(uint kind, uint width, uint height, byte[] data, int length)
        {
            inner.Push(kind, width, height, data, length);
            if (kind == ScrcpyStreamReader.ExternalH264AccessUnit && Interlocked.Increment(ref _frames) == 1)
                firstFrame.TrySetResult();
        }
    }
}
