using System.Buffers.Binary;
using System.IO;

namespace IPhoneMirror.App.Services.Android;

/// <summary>Receives media for one external native session.</summary>
internal interface IExternalMediaSink
{
    /// <summary>Kinds: 2 = PCM (width = rate, height = channels),
    /// 9 = H.264 config packet, 10 = H.264 access unit.</summary>
    void Push(uint kind, uint width, uint height, byte[] data, int length);
}

/// <summary>
/// Reads the scrcpy v5 video and audio sockets and forwards packets to the
/// native session (see src/Core/src/Android/ScrcpyProtocol.h for the format).
/// </summary>
internal static class ScrcpyStreamReader
{
    internal const uint ExternalPcm = 2;
    internal const uint ExternalH264Config = 9;
    internal const uint ExternalH264AccessUnit = 10;

    internal const uint CodecH264 = 0x68323634;
    internal const uint CodecDisabled = 0;
    internal const uint CodecConfigurationError = 1;
    internal const uint AudioRaw = 0x00726177;
    internal const int MaxPacketSize = 32 * 1024 * 1024;

    /// <summary>Raw audio from the scrcpy server is always 48 kHz s16 stereo.</summary>
    internal const uint AudioSampleRate = 48000;
    internal const uint AudioChannels = 2;

    /// <summary>
    /// Reads the device name the server sends on the first socket (64 bytes,
    /// NUL-padded UTF-8).
    /// </summary>
    internal static async Task<string> ReadDeviceNameAsync(Stream stream, CancellationToken cancellationToken)
    {
        var name = new byte[64];
        await stream.ReadExactlyAsync(name, cancellationToken).ConfigureAwait(false);
        var length = Array.IndexOf(name, (byte)0);
        return System.Text.Encoding.UTF8.GetString(name, 0, length < 0 ? name.Length : length).Trim();
    }

    /// <summary>Reads the video socket until it closes or is cancelled. Returns
    /// the number of access units forwarded.</summary>
    internal static async Task<long> PumpVideoAsync(Stream stream, IExternalMediaSink sink,
        Action<uint, uint>? sizeChanged, CancellationToken cancellationToken)
    {
        var codec = await ReadCodecIdAsync(stream, cancellationToken).ConfigureAwait(false);
        if (codec == CodecConfigurationError)
            throw new InvalidDataException("The Android device rejected the video configuration.");
        if (codec != CodecH264)
            throw new InvalidDataException($"Unsupported Android video codec 0x{codec:X8}.");
        var header = new byte[12];
        var buffer = Array.Empty<byte>();
        uint width = 0, height = 0;
        long frames = 0;
        while (true)
        {
            if (!await TryReadExactlyAsync(stream, header, cancellationToken).ConfigureAwait(false))
                return frames;
            if ((header[0] & 0x80) != 0)
            {
                width = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(4));
                height = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(8));
                if (width is 0 or > 16384 || height is 0 or > 16384)
                    throw new InvalidDataException("Invalid Android session size.");
                sizeChanged?.Invoke(width, height);
                continue;
            }
            var flags = BinaryPrimitives.ReadUInt64BigEndian(header);
            var size = ReadPacketSize(header);
            if (buffer.Length < size) buffer = GC.AllocateUninitializedArray<byte>(size);
            await stream.ReadExactlyAsync(buffer.AsMemory(0, size), cancellationToken).ConfigureAwait(false);
            var config = (flags & (1UL << 62)) != 0;
            if (config)
            {
                sink.Push(ExternalH264Config, width, height, buffer, size);
            }
            else
            {
                sink.Push(ExternalH264AccessUnit, 0, 0, buffer, size);
                frames++;
            }
        }
    }

    /// <summary>Reads the audio socket. Returns false when the device has no
    /// audio for this session (Android 10 and older, or capture refused).</summary>
    internal static async Task<bool> PumpAudioAsync(Stream stream, IExternalMediaSink sink,
        CancellationToken cancellationToken)
    {
        var codec = await ReadCodecIdAsync(stream, cancellationToken).ConfigureAwait(false);
        if (codec == CodecDisabled) return false;
        if (codec == CodecConfigurationError)
            throw new InvalidDataException("The Android device rejected the audio configuration.");
        if (codec != AudioRaw)
            throw new InvalidDataException($"Unsupported Android audio codec 0x{codec:X8}.");
        var header = new byte[12];
        var buffer = Array.Empty<byte>();
        const int frameBytes = (int)AudioChannels * 2;
        while (await TryReadExactlyAsync(stream, header, cancellationToken).ConfigureAwait(false))
        {
            var flags = BinaryPrimitives.ReadUInt64BigEndian(header);
            var size = ReadPacketSize(header);
            if (buffer.Length < size) buffer = GC.AllocateUninitializedArray<byte>(size);
            await stream.ReadExactlyAsync(buffer.AsMemory(0, size), cancellationToken).ConfigureAwait(false);
            // Raw audio has no codec config; skip any, and drop malformed tails.
            if ((flags & (1UL << 62)) != 0 || size % frameBytes != 0) continue;
            sink.Push(ExternalPcm, AudioSampleRate, AudioChannels, buffer, size);
        }
        return true;
    }

    private static int ReadPacketSize(byte[] header)
    {
        var size = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(8));
        if (size == 0 || size > MaxPacketSize)
            throw new InvalidDataException("Invalid Android media packet size.");
        return (int)size;
    }

    private static async Task<uint> ReadCodecIdAsync(Stream stream, CancellationToken cancellationToken)
    {
        var id = new byte[4];
        await stream.ReadExactlyAsync(id, cancellationToken).ConfigureAwait(false);
        return BinaryPrimitives.ReadUInt32BigEndian(id);
    }

    private static async Task<bool> TryReadExactlyAsync(Stream stream, byte[] buffer,
        CancellationToken cancellationToken)
    {
        var read = 0;
        while (read < buffer.Length)
        {
            var count = await stream.ReadAsync(buffer.AsMemory(read), cancellationToken).ConfigureAwait(false);
            if (count == 0)
            {
                if (read == 0) return false;  // clean end between packets
                throw new EndOfStreamException("Android stream ended mid-header.");
            }
            read += count;
        }
        return true;
    }
}
