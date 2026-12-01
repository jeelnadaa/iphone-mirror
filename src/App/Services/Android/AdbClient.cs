using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace IPhoneMirror.App.Services.Android;

/// <summary>An Android device as reported by the ADB server.</summary>
internal sealed record AdbDevice(string Serial, string State, string? Model, string? Product,
    string? TransportId)
{
    /// <summary>True for devices reachable over Wi-Fi (wireless debugging or tcpip).</summary>
    internal bool IsNetwork => Serial.Contains(':', StringComparison.Ordinal) ||
        Serial.StartsWith("adb-", StringComparison.Ordinal);

    internal bool IsReady => State == "device";

    internal string DisplayName => string.IsNullOrWhiteSpace(Model)
        ? Serial : Model.Replace('_', ' ');
}

/// <summary>
/// Minimal client for the ADB host protocol (the TCP service `adb start-server`
/// listens on, port 5037). Talking to the server directly avoids parsing
/// adb.exe console output and keeps one connection per stream. Requests are
/// a 4-hex-digit length and an ASCII command; replies start with OKAY or FAIL.
/// </summary>
internal sealed class AdbClient
{
    internal const int DefaultPort = 5037;
    private const int MaxMessageLength = 1024 * 1024;
    private readonly EndPoint _server;

    internal AdbClient(EndPoint? server = null) =>
        _server = server ?? new IPEndPoint(IPAddress.Loopback, DefaultPort);

    /// <summary>Opens a connection to the ADB server.</summary>
    internal async Task<NetworkStream> ConnectAsync(CancellationToken cancellationToken)
    {
        var socket = new Socket(_server.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
        {
            NoDelay = true,
        };
        try
        {
            await socket.ConnectAsync(_server, cancellationToken).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    internal async Task<int> GetServerVersionAsync(CancellationToken cancellationToken)
    {
        await using var stream = await ConnectAsync(cancellationToken).ConfigureAwait(false);
        await SendRequestAsync(stream, "host:version", cancellationToken).ConfigureAwait(false);
        var reply = await ReadLengthPrefixedAsync(stream, cancellationToken).ConfigureAwait(false);
        return int.Parse(reply, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
    }

    internal async Task<IReadOnlyList<AdbDevice>> GetDevicesAsync(CancellationToken cancellationToken)
    {
        await using var stream = await ConnectAsync(cancellationToken).ConfigureAwait(false);
        await SendRequestAsync(stream, "host:devices-l", cancellationToken).ConfigureAwait(false);
        return ParseDevices(await ReadLengthPrefixedAsync(stream, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// Streams device-list changes until cancelled. Each callback receives the
    /// complete current list.
    /// </summary>
    internal async Task TrackDevicesAsync(Action<IReadOnlyList<AdbDevice>> changed,
        CancellationToken cancellationToken)
    {
        await using var stream = await ConnectAsync(cancellationToken).ConfigureAwait(false);
        await SendRequestAsync(stream, "host:track-devices-l", cancellationToken).ConfigureAwait(false);
        while (!cancellationToken.IsCancellationRequested)
            changed(ParseDevices(await ReadLengthPrefixedAsync(stream, cancellationToken).ConfigureAwait(false)));
    }

    /// <summary>
    /// Opens a device service (for example <c>shell:...</c> or
    /// <c>localabstract:name</c>) and returns the raw stream to it.
    /// </summary>
    internal async Task<NetworkStream> OpenServiceAsync(string serial, string service,
        CancellationToken cancellationToken)
    {
        ValidateSerial(serial);
        var stream = await ConnectAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await SendRequestAsync(stream, "host:transport:" + serial, cancellationToken).ConfigureAwait(false);
            await SendRequestAsync(stream, service, cancellationToken).ConfigureAwait(false);
            return stream;
        }
        catch
        {
            await stream.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Runs a shell command and returns its combined output.</summary>
    internal async Task<string> ShellAsync(string serial, string command,
        CancellationToken cancellationToken)
    {
        await using var stream = await OpenServiceAsync(serial, "shell:" + command, cancellationToken)
            .ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Pushes a file to the device through the sync service.</summary>
    internal async Task PushAsync(string serial, Stream content, string remotePath,
        int mode, DateTimeOffset modified, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(remotePath) || remotePath.Length > 1024 ||
            !remotePath.StartsWith('/') || remotePath.Contains(',', StringComparison.Ordinal))
            throw new ArgumentException("Invalid remote path.", nameof(remotePath));
        await using var stream = await OpenServiceAsync(serial, "sync:", cancellationToken).ConfigureAwait(false);
        var target = Encoding.UTF8.GetBytes(remotePath + "," + mode.ToString(CultureInfo.InvariantCulture));
        await WriteSyncHeaderAsync(stream, "SEND", target.Length, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(target, cancellationToken).ConfigureAwait(false);
        var buffer = new byte[64 * 1024];
        int read;
        while ((read = await content.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            await WriteSyncHeaderAsync(stream, "DATA", read, cancellationToken).ConfigureAwait(false);
            await stream.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }
        await WriteSyncHeaderAsync(stream, "DONE", checked((int)modified.ToUnixTimeSeconds()),
            cancellationToken).ConfigureAwait(false);
        var reply = new byte[8];
        await stream.ReadExactlyAsync(reply, cancellationToken).ConfigureAwait(false);
        var id = Encoding.ASCII.GetString(reply, 0, 4);
        var length = BinaryPrimitives.ReadInt32LittleEndian(reply.AsSpan(4));
        if (id == "OKAY") return;
        if (id == "FAIL" && length is >= 0 and <= MaxMessageLength)
        {
            var message = new byte[length];
            await stream.ReadExactlyAsync(message, cancellationToken).ConfigureAwait(false);
            throw new AdbException("Push failed: " + Encoding.UTF8.GetString(message));
        }
        throw new AdbException("Unexpected sync reply: " + id);
    }

    internal static async Task SendRequestAsync(Stream stream, string request,
        CancellationToken cancellationToken)
    {
        var payload = Encoding.UTF8.GetBytes(request);
        if (payload.Length > 0xFFFF) throw new ArgumentException("ADB request is too long.", nameof(request));
        var header = Encoding.ASCII.GetBytes(payload.Length.ToString("X4", CultureInfo.InvariantCulture));
        await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        var status = new byte[4];
        await stream.ReadExactlyAsync(status, cancellationToken).ConfigureAwait(false);
        var text = Encoding.ASCII.GetString(status);
        if (text == "OKAY") return;
        if (text == "FAIL")
            throw new AdbException(await ReadLengthPrefixedAsync(stream, cancellationToken).ConfigureAwait(false));
        throw new AdbException("Unexpected ADB reply: " + text);
    }

    internal static async Task<string> ReadLengthPrefixedAsync(Stream stream,
        CancellationToken cancellationToken)
    {
        var header = new byte[4];
        await stream.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
        if (!int.TryParse(Encoding.ASCII.GetString(header), NumberStyles.HexNumber,
                CultureInfo.InvariantCulture, out var length) || length < 0 || length > MaxMessageLength)
            throw new AdbException("Invalid ADB message length.");
        var payload = new byte[length];
        await stream.ReadExactlyAsync(payload, cancellationToken).ConfigureAwait(false);
        return Encoding.UTF8.GetString(payload);
    }

    /// <summary>Parses <c>host:devices-l</c> output lines.</summary>
    internal static IReadOnlyList<AdbDevice> ParseDevices(string text)
    {
        var devices = new List<AdbDevice>();
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0) continue;
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;
            string? Value(string key) => parts.Skip(2)
                .FirstOrDefault(part => part.StartsWith(key + ":", StringComparison.Ordinal))?[(key.Length + 1)..];
            devices.Add(new AdbDevice(parts[0], parts[1], Value("model"), Value("product"),
                Value("transport_id")));
        }
        return devices;
    }

    private static async Task WriteSyncHeaderAsync(Stream stream, string id, int value,
        CancellationToken cancellationToken)
    {
        var header = new byte[8];
        Encoding.ASCII.GetBytes(id, header);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4), value);
        await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
    }

    private static void ValidateSerial(string serial)
    {
        // Serials are device-reported; refuse anything that could alter the
        // host request (the protocol is plain text).
        if (string.IsNullOrWhiteSpace(serial) || serial.Length > 256 ||
            serial.Any(character => char.IsControl(character) || char.IsWhiteSpace(character)))
            throw new ArgumentException("Invalid device serial.", nameof(serial));
    }
}

internal sealed class AdbException(string message) : Exception(message);
