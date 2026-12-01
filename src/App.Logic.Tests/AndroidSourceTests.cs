using System.IO;
using IPhoneMirror.App.Interop;
using IPhoneMirror.App.Models;
using IPhoneMirror.App.Services;
using IPhoneMirror.App.Services.Android;

/// <summary>
/// Android sources in the device list: the ADB device factory, labels, and
/// the predicates that keep Android devices out of Apple-only flows.
/// </summary>
internal static class AndroidSourceTests
{
    internal static void Run(string sourceDirectory)
    {
        DeviceFactoryAndLabels();
        AppleDevicesUnchanged();
        RoutingContracts(sourceDirectory);
    }

    private static void DeviceFactoryAndLabels()
    {
        var usb = DeviceViewModel.FromAndroid(
            new AdbDevice("R5CT1234ABC", "device", "SM_S918B", "dm3qxxx", "3"), "14");
        Require(usb.Udid == "android://R5CT1234ABC" && usb.AndroidSerial == "R5CT1234ABC",
            "Android UDIDs use the android:// scheme around the ADB serial");
        Require(usb.IsAndroid && !usb.IsWireless && !usb.IsMediaCast && !usb.IsPairedNetwork,
            "an Android device is its own kind");
        Require(usb.IsExternalSource && !usb.IsAppleUsb,
            "Android mirrors through an external session, never USB QuickTime");
        Require(usb.Ready && usb.DisplayName == "SM S918B" && usb.ModelDisplay == "SM S918B",
            "display name and model come from the ADB model");
        Require(usb.OsDisplay == "Android 14" && usb.CardSystemVersion == "Android 14",
            "system version reads Android <release>");
        Require(usb.ConnectionType == "USB (ADB)" && usb.CardTransport == "USB (ADB)" &&
            usb.ShortUdid == "R5CT1234ABC", "USB transport label");
        Require(usb.StatusDisplay == "AndroidStatusReady" && usb.CardStatusDisplay == "DeviceCardStatusReady",
            "ready status");
        Require(!usb.HasPendingWiredReadiness && !usb.IsTablet,
            "no Apple wired-readiness spinner for Android");
        Require(!DeviceActionService.CanExecute(usb), "Apple restart/shutdown actions never target Android");

        var wifi = DeviceViewModel.FromAndroid(
            new AdbDevice("192.168.1.20:5555", "device", "Pixel_8", null, null), null);
        Require(wifi.CardTransport == "Wi-Fi (ADB)" && wifi.OsDisplay == "Android",
            "network serials are Wi-Fi (ADB); a missing version reads Android");
        var mdns = DeviceViewModel.FromAndroid(
            new AdbDevice("adb-R5CT1234ABC-xyz._adb-tls-connect._tcp", "device", "Pixel_8", null, null), "15");
        Require(mdns.CardTransport == "Wi-Fi (ADB)", "wireless-debugging serials are Wi-Fi (ADB)");

        var unauthorized = DeviceViewModel.FromAndroid(
            new AdbDevice("R5CT1234ABC", "unauthorized", null, null, null), null);
        Require(!unauthorized.Ready && unauthorized.StatusDisplay == "AndroidStatusUnauthorized" &&
            unauthorized.CardStatusDisplay == "AndroidStatusUnauthorized" && unauthorized.DisplayName == "R5CT1234ABC",
            "unauthorized devices ask to allow USB debugging");
        var offline = DeviceViewModel.FromAndroid(new AdbDevice("R5CT1234ABC", "offline", null, null, null), null);
        Require(!offline.Ready && offline.StatusDisplay == "AndroidStatusOffline", "offline status");

        var changes = new HashSet<string>();
        unauthorized.PropertyChanged += (_, args) => changes.Add(args.PropertyName!);
        unauthorized.UpdateFrom(usb);
        Require(unauthorized.Ready && unauthorized.DisplayName == "SM S918B" && unauthorized.OsDisplay == "Android 14" &&
            changes.Contains(nameof(DeviceViewModel.StatusDisplay)) && changes.Contains(nameof(DeviceViewModel.Ready)),
            "allowing USB debugging updates the same card");

        var list = DeviceViewModel.FromAndroid([
            new AdbDevice("A", "device", "One", null, null),
            new AdbDevice("A", "device", "One", null, null),
            new AdbDevice("B", "unauthorized", null, null, null),
            new AdbDevice("", "device", null, null, null),
        ], serial => serial == "A" ? "13" : null);
        Require(list.Count == 2 && list[0].OsVersion == "13" && list[1].Udid == "android://B",
            "one source per serial, ADB order, blank serials skipped");

        Require(DeviceViewModel.IsAndroidUdid("ANDROID://x") && !DeviceViewModel.IsAndroidUdid("airplay://x") &&
            !DeviceViewModel.IsAndroidUdid(null) && DeviceViewModel.GetAndroidSerial("android://") is null,
            "UDID scheme helpers");
    }

    private static void AppleDevicesUnchanged()
    {
        var wired = DeviceViewModel.FromNative(new NativeDeviceInfo
        {
            Udid = "00008150-0006650A0144C01C", Name = "My phone", ProductType = "iPhone17,1",
            OsVersion = "18.0", ConnectionType = "USB", State = ConnectionState.Ready,
        }, DeviceAppearance.Unknown);
        Require(wired.IsAppleUsb && !wired.IsAndroid && !wired.IsExternalSource && wired.AndroidSerial is null,
            "a wired iPhone stays on the Apple USB path");
        Require(wired.OsDisplay == "iOS 18.0" && wired.CardTransport == "USB", "Apple labels unchanged");
        var network = DeviceViewModel.FromPairedNetwork(new("00008150-0006650A0144C01C", "My phone", "iPhone17,1", "18.0"), null);
        Require(network.IsExternalSource && !network.IsAppleUsb && !network.IsAndroid,
            "CoreDevice network sources remain external and Apple");
        var cast = DeviceViewModel.CreateMediaCast();
        Require(!cast.IsAppleUsb && !cast.IsAndroid && !cast.IsExternalSource, "media cast is neither");
    }

    private static void RoutingContracts(string sourceDirectory)
    {
        string Read(params string[] parts) =>
            File.ReadAllText(Path.Combine([sourceDirectory, "App", .. parts])).ReplaceLineEndings("\n");
        var main = Read("ViewModels", "MainViewModel.cs");
        var core = Read("ViewModels", "MainViewModel.CoreDeviceDisplay.cs");
        var android = Read("ViewModels", "MainViewModel.Android.cs");
        var resolver = Read("Services", "DeviceIdentityResolver.cs");
        var autoControl = Read("ViewModels", "MainViewModel.MirroringAutoControl.cs");
        var hub = Read("ViewModels", "MainViewModel.DeviceHub.cs");

        Require(main.Contains("if (requestedDevice.IsExternalSource)\n        {\n            await StartPairedNetworkCaptureAsync(requestedDevice);"),
            "Start routes Android through the external-session lifecycle");
        Require(main.Contains("if (device.IsExternalSource)\n        {\n            if (_sessions.Get(device.Udid) is { HasSession: true"),
            "independent windows start Android through the same lifecycle");
        Require(core.Contains("? AndroidMirrorStarter ?? StartAndroidMirrorAsync"),
            "the external lifecycle picks the Android starter");
        Require(android.Contains("_core.CreateExternalSession(device.Udid,") &&
            android.Contains("state.ExternalCapture = feed;") &&
            android.Contains("feed.FirstFrame.WaitAsync(") &&
            android.Contains("await feed.Completion;") && android.Contains("await StopDeviceSessionAsync(udid, handle);"),
            "Android uses an external session, waits for the first frame and stops on disconnect");
        Require(main.Contains("if (SelectedDevice?.IsExternalSource == true)") &&
            main.Contains("IsPairedNetwork: false, IsAndroid: false } selected) return;"),
            "the Apple filter-driver inspection never runs for Android");
        Require(main.Contains("device.IsAppleUsb && device.State != ConnectionState.UsbPresentNoMux") &&
            main.Contains(".FirstOrDefault(device => device.IsAppleUsb)?.Udid;") &&
            main.Contains("!device.IsMediaCast && !device.IsAndroid && device.State != ConnectionState.Disconnected"),
            "USB/wireless bridge control never targets Android");
        Require(resolver.Contains("if (device.IsAndroid)\n            return new(null, DeviceIdentityType.Wired, device.Udid, DeviceIdentityResolutionState.Invalid);"),
            "Android has no Apple identity");
        Require(autoControl.Contains("DeviceViewModel.IsAndroidUdid(state.Udid)) return;"),
            "automatic control after mirroring skips Android");
        Require(hub.Contains("device.IsMediaCast || device.IsAndroid || !Devices.Contains(device)"),
            "DeviceHub (file transfer, apps) never connects to Android");
        Require(main.Contains("foreach (var android in AndroidDeviceSnapshot())"),
            "ADB discovery merges into Sources");
        Require(android.Contains("IsUiPreviewMode: true }") && android.Contains("Task.Run(() => RunAndroidDiscoveryAsync"),
            "ADB discovery runs in the background and never in UI preview mode");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("Android source test failed: " + message);
    }
}
