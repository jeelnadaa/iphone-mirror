using System.Globalization;
using System.IO;
using System.Security.Cryptography;

namespace IPhoneMirror.App.Services.Android;

/// <summary>Capture options passed to the scrcpy server on the device.</summary>
internal sealed record ScrcpyOptions
{
    /// <summary>0 keeps the device's native resolution.</summary>
    internal int MaxSize { get; init; }
    internal int MaxFps { get; init; } = 60;
    internal int VideoBitRate { get; init; } = 16_000_000;
    internal bool Audio { get; init; } = true;
    /// <summary>Android 13+: keep playing audio on the phone while capturing.</summary>
    internal bool AudioDuplicate { get; init; }
    internal bool Control { get; init; } = true;
    internal bool StayAwake { get; init; } = true;

    internal string ToArguments(int scid) => string.Join(' ',
        "scid=" + scid.ToString("x8", CultureInfo.InvariantCulture),
        "log_level=info",
        "tunnel_forward=true",
        "video_codec=h264",
        "max_size=" + MaxSize.ToString(CultureInfo.InvariantCulture),
        "max_fps=" + MaxFps.ToString(CultureInfo.InvariantCulture),
        "video_bit_rate=" + VideoBitRate.ToString(CultureInfo.InvariantCulture),
        "audio=" + Bool(Audio),
        "audio_codec=raw",
        "audio_dup=" + Bool(AudioDuplicate),
        "control=" + Bool(Control),
        "stay_awake=" + Bool(StayAwake));

    private static string Bool(bool value) => value ? "true" : "false";
}

/// <summary>
/// One running scrcpy server on a device, with its sockets. The server stops
/// and removes its jar when the sockets close.
/// </summary>
internal sealed class ScrcpyServerSession : IAsyncDisposable
{
    /// <summary>Must equal the bundled server's version exactly.</summary>
    internal const string ServerVersion = "5.0.1";
    internal const string RemotePath = "/data/local/tmp/scrcpy-server.jar";
    private const int ConnectAttempts = 60;
    private static readonly TimeSpan ConnectRetryDelay = TimeSpan.FromMilliseconds(100);

    private ScrcpyServerSession(Stream shell, Stream video, Stream? audio, Stream? control, string deviceName)
    {
        Shell = shell;
        Video = video;
        Audio = audio;
        Control = control;
        DeviceName = deviceName;
    }

    internal Stream Shell { get; }
    internal Stream Video { get; }
    internal Stream? Audio { get; }
    internal Stream? Control { get; }
    internal string DeviceName { get; }

    internal static string BuildCommand(int scid, ScrcpyOptions options) =>
        $"CLASSPATH={RemotePath} app_process / com.genymobile.scrcpy.Server {ServerVersion} " +
        options.ToArguments(scid);

    internal static async Task<ScrcpyServerSession> StartAsync(AdbClient adb, string serial,
        string serverJar, ScrcpyOptions options, CancellationToken cancellationToken)
    {
        await using (var jar = File.OpenRead(serverJar))
        {
            await adb.PushAsync(serial, jar, RemotePath, 420, DateTimeOffset.UtcNow, cancellationToken)
                .ConfigureAwait(false);
        }
        // 31-bit random id so several clients can share one device.
        var scid = RandomNumberGenerator.GetInt32(0, int.MaxValue);
        var socketName = "localabstract:scrcpy_" + scid.ToString("x8", CultureInfo.InvariantCulture);
        var shell = await adb.OpenServiceAsync(serial, "shell:" + BuildCommand(scid, options), cancellationToken)
            .ConfigureAwait(false);
        var opened = new List<Stream>();
        try
        {
            // The server needs a moment to start listening. With a forward
            // tunnel adb accepts the connection immediately, so the dummy
            // byte on the first socket is what proves the server is there.
            Stream? video = null;
            for (var attempt = 0; attempt < ConnectAttempts && video is null; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Stream? candidate = null;
                try
                {
                    candidate = await adb.OpenServiceAsync(serial, socketName, cancellationToken).ConfigureAwait(false);
                    var dummy = new byte[1];
                    await candidate.ReadExactlyAsync(dummy, cancellationToken).ConfigureAwait(false);
                    video = candidate;
                }
                catch (Exception error) when (error is IOException or AdbException or EndOfStreamException)
                {
                    if (candidate is not null) await candidate.DisposeAsync().ConfigureAwait(false);
                    await Task.Delay(ConnectRetryDelay, cancellationToken).ConfigureAwait(false);
                }
            }
            if (video is null)
                throw new AdbException("The Android mirroring server did not start. Unlock the phone and try again.");
            opened.Add(video);
            var name = await ScrcpyStreamReader.ReadDeviceNameAsync(video, cancellationToken).ConfigureAwait(false);
            Stream? audio = null, control = null;
            if (options.Audio)
            {
                audio = await adb.OpenServiceAsync(serial, socketName, cancellationToken).ConfigureAwait(false);
                opened.Add(audio);
            }
            if (options.Control)
            {
                control = await adb.OpenServiceAsync(serial, socketName, cancellationToken).ConfigureAwait(false);
                opened.Add(control);
            }
            return new ScrcpyServerSession(shell, video, audio, control, name);
        }
        catch
        {
            foreach (var stream in opened) await stream.DisposeAsync().ConfigureAwait(false);
            await shell.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Control is not null) await Control.DisposeAsync().ConfigureAwait(false);
        if (Audio is not null) await Audio.DisposeAsync().ConfigureAwait(false);
        await Video.DisposeAsync().ConfigureAwait(false);
        await Shell.DisposeAsync().ConfigureAwait(false);
    }
}
