using System.IO;
using IPhoneMirror.App.Interop;
using IPhoneMirror.App.Localization;
using IPhoneMirror.App.Models;
using IPhoneMirror.App.Services;
using IPhoneMirror.App.Services.Android;

namespace IPhoneMirror.App.ViewModels;

/// <summary>
/// Android sources: ADB discovery merged into Sources, and Start/Stop through
/// an external native session fed by the scrcpy server. Android devices use
/// the same lifecycle as CoreDevice network mirroring (an external session
/// whose feed is stored in <see cref="DeviceCaptureState.ExternalCapture"/>)
/// and never enter Apple driver, usbmux, QuickTime or bridge flows.
/// </summary>
internal sealed partial class MainViewModel
{
    private static readonly TimeSpan AndroidFirstFrameTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan AndroidPropertyTimeout = TimeSpan.FromSeconds(3);
    private readonly object _androidGate = new();
    private readonly Dictionary<string, string> _androidVersions = new(StringComparer.Ordinal);
    private IReadOnlyList<DeviceViewModel> _androidDevices = [];
    private AdbClient? _androidAdb;
    private Task? _androidDiscovery;
    private long _androidDiscoverySequence;

    internal Func<DeviceViewModel, CancellationToken, Task>? AndroidMirrorStarter { get; set; }

    /// <summary>The Android devices from the latest ADB report.</summary>
    internal IReadOnlyList<DeviceViewModel> AndroidDeviceSnapshot()
    {
        lock (_androidGate) return _androidDevices;
    }

    /// <summary>
    /// Starts ADB discovery once, in the background. Never blocks startup:
    /// when ADB is not installed this logs once and ends.
    /// </summary>
    private void EnsureAndroidDiscoveryStarted()
    {
        if (_androidDiscovery is not null || _disposed ||
            System.Windows.Application.Current is App { IsUiPreviewMode: true } ||
            Environment.GetEnvironmentVariable("IPHONE_MIRROR_DISABLE_ANDROID") == "1") return;
        var cancellation = _shutdownCancellation.Token;
        _androidDiscovery = Task.Run(() => RunAndroidDiscoveryAsync(cancellation), cancellation);
    }

    private async Task RunAndroidDiscoveryAsync(CancellationToken cancellation)
    {
        var retry = TimeSpan.FromSeconds(2);
        var reportedMissing = false;
        while (!cancellation.IsCancellationRequested)
        {
            AdbClient? adb = null;
            try { adb = await AdbLocator.EnsureServerAsync(cancellation).ConfigureAwait(false); }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { return; }
            catch (Exception error) { DiagnosticLogger.Exception("android", "adb_start_failed", error); }
            if (adb is null)
            {
                if (!reportedMissing)
                    DiagnosticLogger.Info("android", "adb_unavailable", ("install", AdbLocator.InstallCommand));
                reportedMissing = true;
                PublishAndroidDevices([], Interlocked.Increment(ref _androidDiscoverySequence));
                // ADB may be installed while the app runs. Check again rarely.
                try { await Task.Delay(TimeSpan.FromMinutes(1), cancellation).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
                continue;
            }
            reportedMissing = false;
            _androidAdb = adb;
            try
            {
                await adb.TrackDevicesAsync(devices =>
                    _ = UpdateAndroidDevicesAsync(adb, devices,
                        Interlocked.Increment(ref _androidDiscoverySequence), cancellation),
                    cancellation).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { return; }
            catch (Exception error)
            {
                // The ADB server stopped (for example `adb kill-server`).
                DiagnosticLogger.Info("android", "adb_tracking_stopped", ("error", AppLog.Error(error)));
            }
            PublishAndroidDevices([], Interlocked.Increment(ref _androidDiscoverySequence));
            try { await Task.Delay(retry, cancellation).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            retry = TimeSpan.FromSeconds(Math.Min(retry.TotalSeconds * 2, 30));
        }
    }

    private async Task UpdateAndroidDevicesAsync(AdbClient adb, IReadOnlyList<AdbDevice> devices,
        long sequence, CancellationToken cancellation)
    {
        try
        {
            foreach (var device in devices.Where(device => device.IsReady))
            {
                lock (_androidGate)
                    if (_androidVersions.ContainsKey(device.Serial)) continue;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                timeout.CancelAfter(AndroidPropertyTimeout);
                try
                {
                    var version = (await adb.ShellAsync(device.Serial, "getprop ro.build.version.release",
                        timeout.Token).ConfigureAwait(false)).Trim();
                    lock (_androidGate) _androidVersions[device.Serial] = version;
                }
                catch (Exception error) when (error is IOException or AdbException or
                    System.Net.Sockets.SocketException or OperationCanceledException &&
                    !cancellation.IsCancellationRequested)
                {
                    DiagnosticLogger.Info("android", "version_read_failed",
                        ("device", AppLog.Device(device.Serial)), ("error", AppLog.Error(error)));
                }
            }
            PublishAndroidDevices(devices, sequence);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception error) { DiagnosticLogger.Exception("android", "device_update_failed", error); }
    }

    private void PublishAndroidDevices(IReadOnlyList<AdbDevice> devices, long sequence)
    {
        lock (_androidGate)
        {
            // Version reads can finish out of order; a newer report wins.
            if (sequence != Interlocked.Read(ref _androidDiscoverySequence)) return;
            _androidDevices = DeviceViewModel.FromAndroid(devices,
                serial => _androidVersions.TryGetValue(serial, out var version) ? version : null);
        }
    }

    private static string AndroidMirrorFailureMessage(Exception error) => error switch
    {
        TimeoutException => LocalizationService.Get("AndroidMirrorNoFrame"),
        InvalidOperationException => error.Message,
        _ => LocalizationService.Get("AndroidMirrorFailed"),
    };

    internal string? AndroidMirrorUnavailable(DeviceViewModel device)
    {
        if (!device.IsAndroid || device.AndroidSerial is null) return "AndroidMirrorFailed";
        if (device.State == ConnectionState.Paired) return "AndroidStatusUnauthorized";
        if (!device.Ready) return "AndroidStatusOffline";
        if (_sessions.Get(device.Udid) is { HasSession: true }) return "CoreDeviceMirrorStopFirst";
        return null;
    }

    internal async Task StartAndroidMirrorAsync(DeviceViewModel device, CancellationToken cancellation)
    {
        if (AndroidMirrorUnavailable(device) is { } unavailable)
            throw new InvalidOperationException(LocalizationService.Get(unavailable));
        var serverJar = Path.Combine(AppContext.BaseDirectory, "tools", "android", "scrcpy-server.jar");
        if (!File.Exists(serverJar))
            throw new InvalidOperationException(LocalizationService.Get("AndroidMirrorServerMissing"));
        var adb = _androidAdb ?? await AdbLocator.EnsureServerAsync(cancellation) ??
            throw new InvalidOperationException(LocalizationService.Get("AndroidMirrorFailed"));
        var serial = device.AndroidSerial!;

        await _coreGate.WaitAsync(cancellation);
        var ownsBusy = false;
        try
        {
            if (_disposed || !Devices.Contains(device)) return;
            if (AndroidMirrorUnavailable(device) is { } currentUnavailable)
                throw new InvalidOperationException(LocalizationService.Get(currentUnavailable));
            var state = GetOrCreateIndependentDeviceState(device);
            if (state.IsStarting || state.IsStopping)
                throw new InvalidOperationException(LocalizationService.Get("CoreDeviceMirrorStopFirst"));
            state.IsStarting = true;
            if (!IsBusy)
            {
                IsBusy = true;
                ownsBusy = true;
            }
            try
            {
                var settings = CaptureSessionStartSettings(state);
                var created = await _sessions.CreateAsync(() => _core.CreateExternalSession(device.Udid,
                    settings.PlayAudio, settings.Volume / 100.0, settings.RenderWidth, settings.RenderHeight,
                    (uint)settings.FrameRate, (uint)settings.DecoderPreference), cancellation);
                if (!created.Success || created.Handle is not { } handle)
                    throw new InvalidOperationException(created.Message);
                _sessions.SetHandle(state, handle);
                var adjustments = _core.SetDeviceImageAdjustments(handle,
                    settings.Brightness, settings.Contrast, settings.Saturation, settings.Gamma);
                if (adjustments.Success && (settings.AudioBuffer != ProjectionAudioBuffer.Default ||
                    settings.SyncAudioPreview))
                    adjustments = InvokeDeviceSetting(() => _core.SetDeviceAudioPlaybackPreferences(handle,
                        (uint)settings.AudioBuffer, settings.SyncAudioPreview, false));
                if (!adjustments.Success) throw new InvalidOperationException(adjustments.Message);

                var options = new ScrcpyOptions
                {
                    MaxFps = settings.FrameRate > 0 ? settings.FrameRate : 60,
                    Audio = true,
                    // Touch and keys arrive in a later release; the server
                    // still needs a control socket for clean shutdown.
                    Control = true,
                };
                var feed = await AndroidCaptureFeed.StartAsync(adb, serial, serverJar, options,
                    new NativeExternalSink(_core, handle), cancellation);
                state.ExternalCapture = feed;
                AddDiagnosticLog(AppLog.Event("android_mirror_server_started",
                    ("device", AppLog.Device(device.Udid)), ("name", feed.DeviceName)));
                try { await feed.FirstFrame.WaitAsync(AndroidFirstFrameTimeout, cancellation); }
                catch (IOException)
                {
                    // FirstFrame faults only when the stream ended before a frame.
                    throw new InvalidOperationException(LocalizationService.Get("AndroidMirrorDisconnected"));
                }
                state.PlayAudio = settings.PlayAudio;
                state.MarkVideoSettingsApplied(settings.RenderWidth, settings.RenderHeight, settings.FrameRate,
                    settings.DecoderPreference, settings.Brightness, settings.Contrast, settings.Saturation, settings.Gamma);
                state.IsStarting = false;
                if (DeviceViewModel.UdidEquals(SelectedDevice?.Udid, device.Udid))
                {
                    _activeCaptureUdid = device.Udid;
                    IsCapturing = true;
                    NativeCore.SelectPreviewSession(handle);
                    CaptureStatus = LocalizationService.Get("CaptureStreaming");
                }
                NotifyCaptureSessionChanged();
                OnPropertyChanged(nameof(CurrentSessionHandle));
                AddDiagnosticLog(AppLog.Event("android_mirror_started",
                    ("device", AppLog.Device(device.Udid)), ("width", feed.Width), ("height", feed.Height)));
                _ = ObserveAndroidMirrorAsync(device.Udid, handle.RawHandle, feed);
            }
            catch
            {
                // Disposes the feed (stopping the phone-side server) and the session.
                await _sessions.StopAndDestroyAsync(state);
                throw;
            }
            finally { state.IsStarting = false; }
        }
        finally
        {
            if (ownsBusy) IsBusy = false;
            _coreGate.Release();
        }
    }

    private async Task ObserveAndroidMirrorAsync(string udid, ulong handle, AndroidCaptureFeed feed)
    {
        try
        {
            await feed.Completion;
            if (_disposed || _sessions.Get(udid) is not { IsStopping: false, ExternalCapture: { } external } ||
                !ReferenceEquals(external, feed)) return;
            AddDiagnosticLog(AppLog.Event("android_mirror_disconnected",
                ("device", AppLog.Device(udid)), ("frames", feed.Frames), ("error", feed.Error ?? string.Empty)));
            await StopDeviceSessionAsync(udid, handle);
            if (DeviceViewModel.UdidEquals(SelectedDevice?.Udid, udid) && !HasCaptureSession)
                CaptureStatus = LocalizationService.Get("AndroidMirrorDisconnected");
        }
        catch (Exception error) { DiagnosticLogger.Exception("capture", "android_mirror_disconnected", error); }
    }
}
