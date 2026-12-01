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
    private sealed class RecordingSink : IExternalMediaSink
    {
        internal List<(uint Kind, uint Width, uint Height, byte[] Data)> Pushed { get; } = [];
        public void Push(uint kind, uint width, uint height, byte[] data, int length) =>
            Pushed.Add((kind, width, height, data.AsSpan(0, length).ToArray()));
    }

    private static byte[] SessionPacket(uint width, uint height)
    {
        var packet = new byte[12];
        packet[0] = 0x80;
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(4), width);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(8), height);
        return packet;
    }

    private static byte[] MediaPacket(bool config, bool keyFrame, ulong pts, byte[] payload)
    {
        var packet = new byte[12 + payload.Length];
        var flags = pts | (config ? 1UL << 62 : 0) | (keyFrame ? 1UL << 61 : 0);
        BinaryPrimitives.WriteUInt64BigEndian(packet, flags);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(8), (uint)payload.Length);
        payload.CopyTo(packet, 12);
        return packet;
    }

    private static byte[] Codec(uint id)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, id);
        return bytes;
    }

    private static async Task ReadsScrcpyStreamsAsync()
    {
        byte[] sps = [0, 0, 0, 1, 0x67, 0x64], au = [0, 0, 0, 1, 0x65, 0x88, 0x84];
        var video = new MemoryStream([.. Codec(ScrcpyStreamReader.CodecH264),
            .. SessionPacket(1080, 2340), .. MediaPacket(true, false, 0, sps),
            .. MediaPacket(false, true, 16_666, au),
            .. SessionPacket(2340, 1080), .. MediaPacket(true, false, 0, sps),
            .. MediaPacket(false, true, 33_333, au)]);
        var sink = new RecordingSink();
        var sizes = new List<(uint, uint)>();
        var frames = await ScrcpyStreamReader.PumpVideoAsync(video, sink,
            (width, height) => sizes.Add((width, height)), CancellationToken.None);
        Require(frames == 2 && sizes.SequenceEqual([(1080u, 2340u), (2340u, 1080u)]),
            "video reader reports frames and every session size (rotation)");
        Require(sink.Pushed.Select(item => item.Kind).SequenceEqual([9u, 10u, 9u, 10u]) &&
            sink.Pushed[0] is { Width: 1080, Height: 2340 } && sink.Pushed[2] is { Width: 2340, Height: 1080 } &&
            sink.Pushed[1].Data.SequenceEqual(au), "video reader forwards config and access units with session size");

        var pcm = new byte[4096];
        Array.Fill<byte>(pcm, 7);
        var audio = new MemoryStream([.. Codec(ScrcpyStreamReader.AudioRaw),
            .. MediaPacket(true, false, 0, [1, 2, 3, 4]), .. MediaPacket(false, false, 1, pcm),
            .. MediaPacket(false, false, 2, [1, 2, 3])]);
        var audioSink = new RecordingSink();
        Require(await ScrcpyStreamReader.PumpAudioAsync(audio, audioSink, CancellationToken.None) &&
            audioSink.Pushed.Count == 1 && audioSink.Pushed[0] is { Kind: 2, Width: 48000, Height: 2 } &&
            audioSink.Pushed[0].Data.Length == 4096,
            "audio reader forwards 48 kHz stereo PCM and skips config and partial frames");

        Require(!await ScrcpyStreamReader.PumpAudioAsync(new MemoryStream(Codec(0)), new RecordingSink(),
            CancellationToken.None), "audio disabled by the device (codec id 0) is reported, not an error");
        try
        {
            await ScrcpyStreamReader.PumpVideoAsync(new MemoryStream([.. Codec(1)]), new RecordingSink(),
                null, CancellationToken.None);
            Require(false, "a configuration error must throw");
        }
        catch (InvalidDataException) { }
        try
        {
            var oversized = MediaPacket(false, false, 0, [1]);
            BinaryPrimitives.WriteUInt32BigEndian(oversized.AsSpan(8), 64 * 1024 * 1024);
            await ScrcpyStreamReader.PumpVideoAsync(new MemoryStream([.. Codec(ScrcpyStreamReader.CodecH264),
                .. oversized]), new RecordingSink(), null, CancellationToken.None);
            Require(false, "an oversized packet must throw");
        }
        catch (InvalidDataException) { }

        var name = new byte[64];
        "Pixel 8"u8.CopyTo(name);
        Require(await ScrcpyStreamReader.ReadDeviceNameAsync(new MemoryStream(name), CancellationToken.None) == "Pixel 8",
            "device name metadata is NUL-trimmed");
    }

    internal static async Task RunAsync()
    {
        ParsesDeviceList();
        await ReadsScrcpyStreamsAsync();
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

        Require(ScrcpyServerSession.BuildCommand(0x1234abcd, new ScrcpyOptions()) ==
            "CLASSPATH=/data/local/tmp/scrcpy-server.jar app_process / com.genymobile.scrcpy.Server 5.0.1 " +
            "scid=1234abcd log_level=info tunnel_forward=true video_codec=h264 max_size=0 max_fps=60 " +
            "video_bit_rate=16000000 audio=true audio_codec=raw audio_dup=false control=true stay_awake=true",
            "scrcpy server command uses v5 option names and native resolution by default");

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

        Console.WriteLine("PASS Android ADB client and scrcpy v5 stream reader: devices, transport, shell, sync push, sessions, audio and failures.");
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
