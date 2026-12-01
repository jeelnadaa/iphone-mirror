#pragma once

// Parsing for the scrcpy server socket protocol (Genymobile scrcpy, server
// side Apache-2.0). Android mirroring runs scrcpy-server.jar on the device via
// ADB; this module only interprets the bytes it sends. It is pure and has no
// I/O, so it is fully unit-testable without a phone.
//
// Protocol version: scrcpy 5.x (doc/develop.md at v5.0.1).
//
// Video socket:  [codec id: u32 BE] then, per capture session (a rotation
//                starts a new one), a 12-byte session packet, then media packets.
// Audio socket:  [codec id: u32 BE] then media packets (no session packets).
//
// Session packet: byte 0 MSB = 1, byte 3 bit 0 = client-resized flag,
//                 bytes 4..7 width (u32 BE), bytes 8..11 height (u32 BE).
// Media packet:   [u64 BE: 0 | config | key frame | PTS (u61, us)]
//                 [u32 BE: payload size][payload]

#include "Media/CoreMedia.h"

#include <cstdint>
#include <optional>
#include <span>
#include <vector>

namespace iPhoneMirror::android {

inline constexpr std::uint32_t CodecH264 = 0x68323634;  // "h264"
inline constexpr std::uint32_t CodecH265 = 0x68323635;  // "h265"
inline constexpr std::uint32_t CodecAv1 = 0x00617631;   // "av1"
inline constexpr std::uint32_t AudioRaw = 0x00726177;   // "raw"
inline constexpr std::uint32_t AudioOpus = 0x6f707573;  // "opus"
inline constexpr std::uint32_t AudioAac = 0x00616163;   // "aac"

inline constexpr std::uint32_t CodecVp8 = 0x00767038;   // "vp8"
inline constexpr std::uint32_t CodecVp9 = 0x00767039;   // "vp9"
inline constexpr std::uint32_t AudioFlac = 0x666c6163;  // "flac"

inline constexpr std::size_t CodecIdSize = 4;
inline constexpr std::size_t PacketHeaderSize = 12;
// Generous bound for one encoded frame (4K intra frames are a few MB).
inline constexpr std::uint32_t MaxPacketSize = 32U * 1024U * 1024U;

// A new video capture session; the stream size may have changed.
struct SessionPacket {
    std::uint32_t width{};
    std::uint32_t height{};
    bool client_resized{};
};

// Header of an encoded media packet; `size` payload bytes follow.
struct MediaPacketHeader {
    bool config{};
    bool key_frame{};
    std::int64_t pts_us{};
    std::uint32_t size{};
};

struct StreamPacketHeader {
    std::optional<SessionPacket> session;
    std::optional<MediaPacketHeader> media;
};

[[nodiscard]] std::optional<std::uint32_t> parse_video_codec_id(
    std::span<const std::uint8_t> bytes) noexcept;
[[nodiscard]] std::optional<std::uint32_t> parse_audio_codec_id(
    std::span<const std::uint8_t> bytes) noexcept;
// Parses one 12-byte header: a session packet (video only) or a media
// packet header. Returns nullopt for malformed or oversized headers.
[[nodiscard]] std::optional<StreamPacketHeader> parse_stream_packet_header(
    std::span<const std::uint8_t> bytes) noexcept;

// Splits an Annex-B byte stream (00 00 01 / 00 00 00 01 start codes) into
// NAL unit payloads without start codes.
[[nodiscard]] std::vector<std::span<const std::uint8_t>> split_annex_b(
    std::span<const std::uint8_t> stream);

// Annex-B to 4-byte big-endian length-prefixed samples, as consumed by
// media::MediaFoundationVideoDecoder::decode.
[[nodiscard]] std::vector<std::uint8_t> annex_b_to_length_prefixed(
    std::span<const std::uint8_t> stream);

struct H264Dimensions {
    std::uint32_t width{};
    std::uint32_t height{};
};

// Coded picture size after frame cropping, from an H.264 SPS NAL unit
// (with or without the one-byte NAL header).
[[nodiscard]] std::optional<H264Dimensions> h264_sps_dimensions(
    std::span<const std::uint8_t> sps) noexcept;

// Builds the decoder format from an H.264 config packet (SPS + PPS).
// Dimensions come from the SPS when it parses, otherwise from the fallback
// (the size in the most recent session packet).
[[nodiscard]] std::optional<coremedia::FormatDescription> h264_format_from_config(
    std::span<const std::uint8_t> config_annex_b,
    std::uint32_t fallback_width, std::uint32_t fallback_height);

} // namespace iPhoneMirror::android
