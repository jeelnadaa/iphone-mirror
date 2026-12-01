using System.Diagnostics;
using System.IO;
using System.Net.Sockets;

namespace IPhoneMirror.App.Services.Android;

/// <summary>
/// Finds an installed ADB (Android SDK Platform-Tools) and makes sure its
/// server is running. ADB is not redistributed with iPhoneMirror; users
/// install it once, for example with <c>winget install Google.PlatformTools</c>.
/// </summary>
internal static class AdbLocator
{
    internal const string InstallCommand = "winget install --id Google.PlatformTools";

    internal static IEnumerable<string> CandidatePaths()
    {
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
                     .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            yield return Path.Combine(directory.Trim('"'), "adb.exe");
        foreach (var variable in new[] { "ANDROID_HOME", "ANDROID_SDK_ROOT" })
            if (Environment.GetEnvironmentVariable(variable) is { Length: > 0 } sdk)
                yield return Path.Combine(sdk, "platform-tools", "adb.exe");
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        yield return Path.Combine(local, "Android", "Sdk", "platform-tools", "adb.exe");
        yield return Path.Combine(local, "Microsoft", "WinGet", "Links", "adb.exe");
    }

    internal static string? FindAdb() => CandidatePaths().FirstOrDefault(File.Exists);

    /// <summary>
    /// Returns a client for a running ADB server, starting it when needed.
    /// Returns null when ADB is not installed.
    /// </summary>
    internal static async Task<AdbClient?> EnsureServerAsync(CancellationToken cancellationToken)
    {
        var client = new AdbClient();
        if (await IsRunningAsync(client, cancellationToken).ConfigureAwait(false)) return client;
        if (FindAdb() is not { } adb) return null;
        using (var process = Process.Start(new ProcessStartInfo(adb, "start-server")
               {
                   CreateNoWindow = true,
                   UseShellExecute = false,
                   RedirectStandardOutput = true,
                   RedirectStandardError = true,
               }))
        {
            if (process is null) return null;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        return await IsRunningAsync(client, cancellationToken).ConfigureAwait(false) ? client : null;
    }

    private static async Task<bool> IsRunningAsync(AdbClient client, CancellationToken cancellationToken)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            await client.GetServerVersionAsync(timeout.Token).ConfigureAwait(false);
            return true;
        }
        catch (Exception error) when (error is SocketException or IOException or AdbException or
            OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }
}
