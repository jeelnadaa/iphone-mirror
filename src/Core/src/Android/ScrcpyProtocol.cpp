#include "Android/ScrcpyProtocol.h"

#include "Media/H264.h"
#include "Protocol/QuickTimePacket.h"

namespace iPhoneMirror::android {
namespace {

std::uint32_t read_u32(std::span<const std::uint8_t> bytes, std::size_t offset) noexcept {
    return (static_cast<std::uint32_t>(bytes[offset]) << 24U) |
        (static_cast<std::uint32_t>(bytes[offset + 1]) << 16U) |
        (static_cast<std::uint32_t>(bytes[offset + 2]) << 8U) |
        static_cast<std::uint32_t>(bytes[offset + 3]);
}

std::uint64_t read_u64(std::span<const std::uint8_t> bytes, std::size_t offset) noexcept {
    return (static_cast<std::uint64_t>(read_u32(bytes, offset)) << 32U) |
        read_u32(bytes, offset + 4);
}

// Exp-Golomb reader over an RBSP (emulation-prevention bytes removed).
class BitReader {
public:
    explicit BitReader(std::span<const std::uint8_t> data) : data_(data) {}

    [[nodiscard]] bool failed() const noexcept { return failed_; }

    std::uint32_t bit() noexcept {
        if (position_ >= data_.size() * 8) { failed_ = true; return 0; }
        const auto value = (data_[position_ / 8] >> (7 - position_ % 8)) & 1U;
        ++position_;
        return value;
    }

    std::uint32_t bits(unsigned count) noexcept {
        std::uint32_t value{};
        for (unsigned index = 0; index < count; ++index) value = (value << 1U) | bit();
        return value;
    }

    std::uint32_t ue() noexcept {
        unsigned zeros{};
        while (bit() == 0) {
            if (failed_ || ++zeros > 31) { failed_ = true; return 0; }
        }
        return zeros == 0 ? 0 : ((1U << zeros) - 1U) + bits(zeros);
    }

    std::int32_t se() noexcept {
        const auto code = ue();
        return (code & 1U) ? static_cast<std::int32_t>((code + 1) / 2)
                           : -static_cast<std::int32_t>(code / 2);
    }

private:
    std::span<const std::uint8_t> data_;
    std::size_t position_{};
    bool failed_{};
};

std::vector<std::uint8_t> rbsp(std::span<const std::uint8_t> nal) {
    std::vector<std::uint8_t> out;
    out.reserve(nal.size());
    unsigned zeros{};
    for (const auto byte : nal) {
        if (zeros >= 2 && byte == 0x03) { zeros = 0; continue; }
        zeros = byte == 0 ? zeros + 1 : 0;
        out.push_back(byte);
    }
    return out;
}

void skip_scaling_list(BitReader& reader, int size) noexcept {
    int last = 8;
    int next = 8;
    for (int index = 0; index < size; ++index) {
        if (next != 0) next = (last + reader.se() + 256) % 256;
        last = next == 0 ? last : next;
    }
}

} // namespace

std::optional<std::uint32_t> parse_video_codec_id(std::span<const std::uint8_t> bytes) noexcept {
    if (bytes.size() < CodecIdSize) return std::nullopt;
    const auto id = read_u32(bytes, 0);
    if (id != CodecH264 && id != CodecH265 && id != CodecAv1 && id != CodecVp8 && id != CodecVp9)
        return std::nullopt;
    return id;
}

std::optional<std::uint32_t> parse_audio_codec_id(std::span<const std::uint8_t> bytes) noexcept {
    if (bytes.size() < 4) return std::nullopt;
    const auto id = read_u32(bytes, 0);
    if (id != AudioRaw && id != AudioOpus && id != AudioAac && id != AudioFlac) return std::nullopt;
    return id;
}

std::optional<StreamPacketHeader> parse_stream_packet_header(
    std::span<const std::uint8_t> bytes) noexcept {
    if (bytes.size() < PacketHeaderSize) return std::nullopt;
    if ((bytes[0] & 0x80U) != 0) {
        const SessionPacket session{
            .width = read_u32(bytes, 4),
            .height = read_u32(bytes, 8),
            .client_resized = (bytes[3] & 0x01U) != 0,
        };
        if (session.width == 0 || session.height == 0 ||
            session.width > 16384 || session.height > 16384) return std::nullopt;
        return StreamPacketHeader{.session = session};
    }
    const auto pts_and_flags = read_u64(bytes, 0);
    const auto size = read_u32(bytes, 8);
    if (size == 0 || size > MaxPacketSize) return std::nullopt;
    constexpr std::uint64_t ConfigFlag = 1ULL << 62U;
    constexpr std::uint64_t KeyFrameFlag = 1ULL << 61U;
    return StreamPacketHeader{.media = MediaPacketHeader{
        .config = (pts_and_flags & ConfigFlag) != 0,
        .key_frame = (pts_and_flags & KeyFrameFlag) != 0,
        .pts_us = static_cast<std::int64_t>(pts_and_flags & (KeyFrameFlag - 1)),
        .size = size,
    }};
}

std::vector<std::span<const std::uint8_t>> split_annex_b(std::span<const std::uint8_t> stream) {
    std::vector<std::span<const std::uint8_t>> units;
    std::size_t index{};
    std::optional<std::size_t> start;
    while (index + 3 <= stream.size()) {
        const bool three = stream[index] == 0 && stream[index + 1] == 0 && stream[index + 2] == 1;
        if (!three) { ++index; continue; }
        if (start) {
            auto end = index;
            // A four-byte start code's leading zero belongs to the separator.
            while (end > *start && stream[end - 1] == 0) --end;
            if (end > *start) units.push_back(stream.subspan(*start, end - *start));
        }
        index += 3;
        start = index;
    }
    if (start && *start < stream.size()) units.push_back(stream.subspan(*start));
    return units;
}

std::vector<std::uint8_t> annex_b_to_length_prefixed(std::span<const std::uint8_t> stream) {
    std::vector<std::uint8_t> out;
    out.reserve(stream.size() + 16);
    for (const auto unit : split_annex_b(stream)) {
        const auto size = static_cast<std::uint32_t>(unit.size());
        out.push_back(static_cast<std::uint8_t>(size >> 24U));
        out.push_back(static_cast<std::uint8_t>(size >> 16U));
        out.push_back(static_cast<std::uint8_t>(size >> 8U));
        out.push_back(static_cast<std::uint8_t>(size));
        out.insert(out.end(), unit.begin(), unit.end());
    }
    return out;
}

std::optional<H264Dimensions> h264_sps_dimensions(std::span<const std::uint8_t> sps) noexcept {
    try {
        if (sps.empty()) return std::nullopt;
        if ((sps[0] & 0x1FU) == 7) sps = sps.subspan(1);  // drop NAL header
        const auto payload = rbsp(sps);
        BitReader reader(payload);
        const auto profile_idc = reader.bits(8);
        reader.bits(16);  // constraint flags + level_idc
        reader.ue();      // seq_parameter_set_id
        std::uint32_t chroma_format_idc = 1;
        bool separate_colour_plane = false;
        if (profile_idc == 100 || profile_idc == 110 || profile_idc == 122 ||
            profile_idc == 244 || profile_idc == 44 || profile_idc == 83 ||
            profile_idc == 86 || profile_idc == 118 || profile_idc == 128 ||
            profile_idc == 138 || profile_idc == 139 || profile_idc == 134 ||
            profile_idc == 135) {
            chroma_format_idc = reader.ue();
            if (chroma_format_idc == 3) separate_colour_plane = reader.bit() != 0;
            reader.ue();   // bit_depth_luma_minus8
            reader.ue();   // bit_depth_chroma_minus8
            reader.bit();  // qpprime_y_zero_transform_bypass_flag
            if (reader.bit() != 0) {  // seq_scaling_matrix_present_flag
                const int lists = chroma_format_idc != 3 ? 8 : 12;
                for (int index = 0; index < lists; ++index)
                    if (reader.bit() != 0) skip_scaling_list(reader, index < 6 ? 16 : 64);
            }
        }
        reader.ue();  // log2_max_frame_num_minus4
        const auto poc_type = reader.ue();
        if (poc_type == 0) {
            reader.ue();
        } else if (poc_type == 1) {
            reader.bit();
            reader.se();
            reader.se();
            const auto cycle = reader.ue();
            if (cycle > 255) return std::nullopt;
            for (std::uint32_t index = 0; index < cycle; ++index) reader.se();
        }
        reader.ue();   // max_num_ref_frames
        reader.bit();  // gaps_in_frame_num_value_allowed_flag
        const auto width_mbs = reader.ue() + 1;
        const auto height_units = reader.ue() + 1;
        const auto frame_mbs_only = reader.bit();
        if (frame_mbs_only == 0) reader.bit();  // mb_adaptive_frame_field_flag
        reader.bit();  // direct_8x8_inference_flag
        std::uint32_t crop_left{}, crop_right{}, crop_top{}, crop_bottom{};
        if (reader.bit() != 0) {
            crop_left = reader.ue();
            crop_right = reader.ue();
            crop_top = reader.ue();
            crop_bottom = reader.ue();
        }
        if (reader.failed() || width_mbs > 1024 || height_units > 1024) return std::nullopt;
        const auto chroma = separate_colour_plane ? 0U : chroma_format_idc;
        const std::uint32_t sub_width = chroma == 1 || chroma == 2 ? 2 : 1;
        const std::uint32_t sub_height = chroma == 1 ? 2 : 1;
        const auto crop_unit_x = chroma == 0 ? 1U : sub_width;
        const auto crop_unit_y = (chroma == 0 ? 1U : sub_height) * (2 - frame_mbs_only);
        const auto coded_width = width_mbs * 16;
        const auto coded_height = (2 - frame_mbs_only) * height_units * 16;
        const auto crop_x = crop_unit_x * (crop_left + crop_right);
        const auto crop_y = crop_unit_y * (crop_top + crop_bottom);
        if (crop_x >= coded_width || crop_y >= coded_height) return std::nullopt;
        return H264Dimensions{coded_width - crop_x, coded_height - crop_y};
    } catch (...) {
        return std::nullopt;
    }
}

std::optional<coremedia::FormatDescription> h264_format_from_config(
    std::span<const std::uint8_t> config_annex_b,
    std::uint32_t fallback_width, std::uint32_t fallback_height) {
    coremedia::FormatDescription format;
    for (const auto unit : split_annex_b(config_annex_b)) {
        if (unit.empty()) continue;
        const auto type = unit[0] & 0x1FU;
        if (type == 7) format.sequence_parameter_sets.emplace_back(unit.begin(), unit.end());
        if (type == 8) format.picture_parameter_sets.emplace_back(unit.begin(), unit.end());
    }
    if (format.sequence_parameter_sets.empty() || format.picture_parameter_sets.empty())
        return std::nullopt;
    const auto& sps = format.sequence_parameter_sets.front();
    const auto dimensions = h264_sps_dimensions(sps);
    format.media_type = quicktime::fourcc('v', 'i', 'd', 'e');
    format.codec = quicktime::fourcc('a', 'v', 'c', '1');
    format.width = dimensions ? dimensions->width : fallback_width;
    format.height = dimensions ? dimensions->height : fallback_height;
    format.nalu_length_size = 4;
    if (const auto sample = h264::sample_format_from_sps(sps)) {
        format.chroma_format = sample->chroma_format;
        format.bit_depth_luma = sample->bit_depth_luma;
        format.bit_depth_chroma = sample->bit_depth_chroma;
    }
    if (format.width == 0 || format.height == 0) return std::nullopt;
    return format;
}

} // namespace iPhoneMirror::android
