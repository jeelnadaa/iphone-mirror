using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using IPhoneMirror.App.Services.Android;

/// <summary>
/// ADB host-protocol client tests against an in-process fake ADB server, so
/// CI covers the wire format without a phone or adb.exe.
/// </summary>
internal static class AndroidAdbTests
{
    internal static async Task RunAsync()
    {
        ParsesDeviceList();
        using var server = new FakeAdbServer();
        var client = new AdbClient(server.EndPoint);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = timeout.Token;

        Require(await client.GetServerVersionAsync(token) == 41, "host:version parses the hex version");

        var devices = await client.GetDevicesAsync(token);
        Require(devices.Count == 2 && devices[0].Model == "Pixel_8" && devices[0].IsReady &&
            devices[1].IsNetwork && !devices[1].IsReady, "host:devices-l returns parsed devices");

        var output = await client.ShellAsync("SER123", "echo hi", token);
        Require(output == "hi\n", "shell service returns command output");
        Require(server.Requests.Contains("host:transport:SER123") &&
            server.Requests.Contains("shell:echo hi"), "shell runs on the selected transport");

        var jar = Encoding.ASCII.GetBytes(new string('j', 150_000));
        await client.PushAsync("SER123", new MemoryStream(jar), "/data/local/tmp/scrcpy-server.jar",
            420, DateTimeOffset.FromUnixTimeSeconds(1_700_000_000), token);
        Require(server.PushedPath == "/data/local/tmp/scrcpy-server.jar,420" &&
            server.PushedContent.SequenceEqual(jar) && server.PushedModified == 1_700_000_000,
            "sync push sends path, mode, chunked data and mtime");

        try
        {
            await client.ShellAsync("missing", "true", token);
            Require(false, "a missing device must fail");
        }
        catch (AdbException error)
        {
            Require(error.Message.Contains("not found", StringComparison.Ordinal),
                "FAIL replies surface the server message");
        }

        try
        {
            await client.ShellAsync("bad serial", "true", token);
            Require(false, "serials with whitespace must be rejected");
        }
        catch (ArgumentException) { }

        Console.WriteLine("PASS Android ADB client: version, device list, transport, shell, sync push and failures.");
    }

    private static void ParsesDeviceList()
    {
        var devices = AdbClient.ParseDevices(
            "R58M123 device usb:1-1 product:beyond1 model:SM_G973F device:beyond1 transport_id:3\n" +
            "192.168.1.5:5555 offline transport_id:4\n" +
            "adb-XYZ._adb-tls-connect._tcp device product:p model:Pixel_8 device:shiba transport_id:5\n\n");
        Require(devices.Count == 3, "device list parses every line");
        Require(devices[0] is { Serial: "R58M123", State: "device", Model: "SM_G973F", TransportId: "3" } &&
            devices[0].DisplayName == "SM G973F" && !devices[0].IsNetwork, "USB device fields parse");
        Require(devices[1].IsNetwork && devices[1].State == "offline" && devices[1].Model is null,
            "tcpip device is a network device");
        Require(devices[2].IsNetwork && devices[2].IsReady, "wireless-debugging device is a ready network device");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("Android ADB test failed: " + message);
    }

    private sealed class FakeAdbServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _accept;

        internal FakeAdbServer()
        {
            _listener.Start();
            _accept = Task.Run(AcceptAsync);
        }

        internal EndPoint EndPoint => _listener.LocalEndpoint;
        internal List<string> Requests { get; } = [];
        internal string? PushedPath { get; private set; }
        internal byte[] PushedContent { get; private set; } = [];
        internal int PushedModified { get; private set; }

        private async Task AcceptAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(_stop.Token); }
                catch (OperationCanceledException) { return; }
                catch (ObjectDisposedException) { return; }
                _ = Task.Run(() => ServeAsync(client));
            }
        }

        private async Task ServeAsync(TcpClient client)
        {
            using (client)
            await using (var stream = client.GetStream())
            {
                try
                {
                    while (true)
                    {
                        var request = await ReadRequestAsync(stream);
                        lock (Requests) Requests.Add(request);
                        switch (request)
                        {
                            case "host:version":
                                await WriteAsync(stream, "OKAY" + Prefixed("0029"));
                                return;
                            case "host:devices-l":
                                await WriteAsync(stream, "OKAY" + Prefixed(
                                    "P1 device product:shiba model:Pixel_8 transport_id:1\n" +
                                    "10.0.0.2:5555 offline transport_id:2\n"));
                                return;
                            case "host:transport:SER123":
                                await WriteAsync(stream, "OKAY");
                                continue;
                            case "shell:echo hi":
                                await WriteAsync(stream, "OKAY" + "hi\n");
                                return;
                            case "sync:":
                                await WriteAsync(stream, "OKAY");
                                await ReceivePushAsync(stream);
                                return;
                            default:
                                if (request.StartsWith("host:transport:", StringComparison.Ordinal))
                                {
                                    await WriteAsync(stream, "FAIL" + Prefixed("device 'missing' not found"));
                                    return;
                                }
                                await WriteAsync(stream, "FAIL" + Prefixed("unknown service"));
                                return;
                        }
                    }
                }
                catch (IOException) { }  // includes EndOfStreamException
            }
        }

        private async Task ReceivePushAsync(NetworkStream stream)
        {
            var header = new byte[8];
            await stream.ReadExactlyAsync(header);
            var length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4));
            var path = new byte[length];
            await stream.ReadExactlyAsync(path);
            PushedPath = Encoding.UTF8.GetString(path);
            using var content = new MemoryStream();
            while (true)
            {
                await stream.ReadExactlyAsync(header);
                var id = Encoding.ASCII.GetString(header, 0, 4);
                var value = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4));
                if (id == "DONE") { PushedModified = value; break; }
                var chunk = new byte[value];
                await stream.ReadExactlyAsync(chunk);
                content.Write(chunk);
            }
            PushedContent = content.ToArray();
            var reply = new byte[8];
            Encoding.ASCII.GetBytes("OKAY", reply);
            await stream.WriteAsync(reply);
        }

        private static async Task<string> ReadRequestAsync(NetworkStream stream)
        {
            var header = new byte[4];
            await stream.ReadExactlyAsync(header);
            var payload = new byte[Convert.ToInt32(Encoding.ASCII.GetString(header), 16)];
            await stream.ReadExactlyAsync(payload);
            return Encoding.UTF8.GetString(payload);
        }

        private static string Prefixed(string text) =>
            Encoding.UTF8.GetByteCount(text).ToString("X4") + text;

        private static Task WriteAsync(NetworkStream stream, string text) =>
            stream.WriteAsync(Encoding.UTF8.GetBytes(text)).AsTask();

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Stop();
            try { _accept.Wait(TimeSpan.FromSeconds(2)); } catch (AggregateException) { }
        }
    }
}
