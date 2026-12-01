#include "Capture/WirelessCaptureSession.h"
#include "Capture/UsbOrientationMonitor.h"
#include "Android/ScrcpyProtocol.h"
#include "Logging.h"

#include <format>

#include <stdexcept>

namespace iPhoneMirror::capture {

WirelessCaptureSession::WirelessCaptureSession(
    std::shared_ptr<WirelessReceiverHub> receiver, std::wstring device_id,
    CapturePreferences preferences)
    : receiver_(std::move(receiver)), device_id_(std::move(device_id)),
      preferences_(preferences) {}

WirelessCaptureSession::~WirelessCaptureSession() { stop(); }

WirelessCaptureSession::WirelessCaptureSession(std::wstring device_id,
    CapturePreferences preferences)
    : device_id_(std::move(device_id)), preferences_(preferences), external_(true) {}

bool WirelessCaptureSession::publish_external(std::uint32_t kind,
    std::uint32_t width, std::uint32_t height, std::span<const std::uint8_t> payload) {
    if (!external_ || !stream_) return false;
    wireless::MessageHeader header{};
    header.payload_size = static_cast<std::uint32_t>(payload.size());
    // 1 is ordinary I420; 5–8 carry SpringBoard interface orientation 1–4
    // with the same I420 payload. Raw replay frames still use kind 1.
    if (kind == 1 || (kind >= 5 && kind <= 8)) {
        const auto chroma_size = ((width + 1ULL) / 2) * ((height + 1ULL) / 2);
        if (width < 2 || height < 2 || width > 8192 || height > 8192 ||
            payload.size() != width * static_cast<std::uint64_t>(height) + 2 * chroma_size) return false;
        header.width = width; header.height = height;
        header.stride[0] = width; header.stride[1] = header.stride[2] = (width + 1) / 2;
        header.plane_size[0] = width * height;
        header.plane_size[1] = header.plane_size[2] = static_cast<std::uint32_t>(chroma_size);
        if (!external_active_.load()) external_state(true);
        stream_->publish_video(header, payload, true, kind == 1 ?
            std::nullopt : detail::springboard_rotation_turns(kind - 4));
    } else if (kind == 2) {
        header.sample_rate = width;
        if (height < 1 || height > 2 || width != 48000 || payload.empty() ||
            payload.size() > 192000 || payload.size() % (height * 2)) return false;
        header.channels = static_cast<std::uint16_t>(height); header.bits_per_sample = 16;
        stream_->publish_audio(header, payload);
    } else if (kind == ExternalKindH264Config || kind == ExternalKindH264AccessUnit) {
        return publish_compressed(kind, width, height, payload);
    } else return false;
    return true;
}

bool WirelessCaptureSession::publish_compressed(std::uint32_t kind, std::uint32_t width,
    std::uint32_t height, std::span<const std::uint8_t> payload) {
    if (payload.empty()) return false;
    std::scoped_lock lock(compressed_mutex_);
    try {
        if (kind == ExternalKindH264Config) {
            auto format = android::h264_format_from_config(payload, width, height);
            if (!format) {
                if (++compressed_rejected_ <= 3) logging::write("external_h264 config_rejected");
                return false;
            }
            const bool unchanged = compressed_format_ && compressed_decoder_ &&
                compressed_format_->sequence_parameter_sets == format->sequence_parameter_sets &&
                compressed_format_->picture_parameter_sets == format->picture_parameter_sets;
            if (unchanged) return true;
            // New stream or new geometry (rotation, resize): publish what the
            // old decoder still holds, then start a fresh decoder.
            if (compressed_decoder_) {
                for (auto& frame : compressed_decoder_->drain())
                    stream_->publish_decoded(std::make_shared<media::DecodedFrame>(std::move(frame)));
            }
            auto decoder = std::make_unique<media::MediaFoundationVideoDecoder>(
                preferences_.decoder_preference, true);
            decoder->configure(*format, preferences_.target_fps == 0 ? 60 : preferences_.target_fps, 1);
            logging::write(std::format("external_h264 configured size={}x{} decoder={} hardware={}",
                format->width, format->height, decoder->selected_decoder_name(),
                decoder->selected_decoder_is_hardware()));
            compressed_decoder_ = std::move(decoder);
            compressed_format_ = std::move(format);
            if (!external_active_.load()) external_state(true);
            return true;
        }
        // Access units before the first config packet cannot be decoded.
        if (!compressed_format_) return true;
        if (!compressed_decoder_) {
            // Rebuild after a decode failure. scrcpy sends config packets only
            // at session start, so the stream format must outlive the decoder.
            auto decoder = std::make_unique<media::MediaFoundationVideoDecoder>(
                preferences_.decoder_preference, true);
            decoder->configure(*compressed_format_,
                preferences_.target_fps == 0 ? 60 : preferences_.target_fps, 1);
            compressed_decoder_ = std::move(decoder);
            logging::write("external_h264 decoder_rebuilt");
        }
        const auto sample = android::annex_b_to_length_prefixed(payload);
        if (sample.empty()) return false;
        constexpr std::int64_t FrameDuration = 166667;  // 60 FPS in 100 ns units
        auto frames = compressed_decoder_->decode(sample, compressed_timestamp_, FrameDuration);
        compressed_timestamp_ += FrameDuration;
        for (auto& decoded : frames) {
            auto frame = std::make_shared<media::DecodedFrame>(std::move(decoded));
            // Android screen encoders produce video-range BT.709 unless the
            // stream says otherwise.
            if (frame->color.primaries == coremedia::ColorPrimaries::Unspecified)
                frame->color.primaries = coremedia::ColorPrimaries::Bt709;
            if (frame->color.transfer == coremedia::TransferFunction::Unspecified)
                frame->color.transfer = coremedia::TransferFunction::Bt709;
            if (frame->color.matrix == coremedia::MatrixCoefficients::Unspecified)
                frame->color.matrix = coremedia::MatrixCoefficients::Bt709;
            if (frame->color.range == coremedia::ColorRange::Unspecified)
                frame->color.range = coremedia::ColorRange::Limited;
            frame->received_at = std::chrono::steady_clock::now();
            stream_->publish_decoded(std::move(frame));
        }
        return true;
    } catch (const std::exception& error) {
        if (++compressed_rejected_ <= 3)
            logging::write(std::format("external_h264 decode_failed error={}", error.what()));
        // Drop this decoder; the next access unit rebuilds one from the
        // retained format (the picture recovers at the next key frame).
        compressed_decoder_.reset();
        return false;
    }
}

void WirelessCaptureSession::external_state(bool active) {
    external_active_.store(active);
    if (external_ && stream_) stream_->set_mirror_state(active ?
        wireless::MirrorSenderState::Active : wireless::MirrorSenderState::Reconnecting);
}

void WirelessCaptureSession::start() {
    if (stream_) throw std::runtime_error("wireless capture is already running");
    if (external_) {
        stream_ = std::make_shared<WirelessClientStream>(device_id_, L"CoreDevice");
        stream_->set_identity(L"CoreDevice", true);
        stream_->attach(preferences_);
        return;
    }
    if (!receiver_) throw std::runtime_error("wireless receiver is unavailable");
    stream_ = receiver_->attach(device_id_, preferences_);
}

void WirelessCaptureSession::stop() noexcept {
    if (!stream_) return;
    stream_->detach();
    stream_.reset();
}

Snapshot WirelessCaptureSession::snapshot() const {
    auto result = stream_ ? stream_->snapshot() : Snapshot{.state = State::Stopped,
        .message = L"Wireless mirroring stopped"};
    if (external_) result.message = !external_active_.load() ? L"CoreDevice reconnecting" :
        result.state == State::Streaming ? L"CoreDevice media streaming" : L"CoreDevice: waiting for a complete decoded frame";
    return result;
}

std::int64_t WirelessCaptureSession::latest_frame_timestamp() const {
    return stream_ ? stream_->latest_frame_timestamp() : 0;
}

std::shared_ptr<const media::DecodedFrame> WirelessCaptureSession::latest_frame() const {
    return stream_ ? stream_->latest_frame() : nullptr;
}

std::shared_ptr<const media::DecodedFrame> WirelessCaptureSession::next_render_frame() {
    return stream_ ? stream_->next_render_frame() : nullptr;
}

std::shared_ptr<const AudioPacket> WirelessCaptureSession::next_audio_packet(
    std::uint64_t after_sequence) const {
    return stream_ ? stream_->next_audio_packet(after_sequence) : nullptr;
}

void WirelessCaptureSession::set_audio_enabled(bool enabled) noexcept {
    preferences_.play_audio = enabled;
    if (stream_) stream_->set_audio_enabled(enabled);
}

void WirelessCaptureSession::set_audio_volume(float volume) noexcept {
    preferences_.audio_volume = volume;
    if (stream_) stream_->set_audio_volume(volume);
}

void WirelessCaptureSession::set_audio_playback_preferences(std::uint32_t buffer, bool sync) {
    if (stream_) stream_->set_audio_playback_preferences(buffer, sync);
}

void WirelessCaptureSession::set_target_fps(std::uint32_t target_fps) noexcept {
    preferences_.target_fps = target_fps;
    if (stream_) stream_->set_target_fps(target_fps);
}

std::uint32_t WirelessCaptureSession::target_fps() const noexcept {
    return stream_ ? stream_->target_fps() : preferences_.target_fps;
}

void WirelessCaptureSession::set_decoder_preference(
    media::DecoderPreference preference) noexcept {
    preferences_.decoder_preference = preference;
}

DecoderSwitchStatus WirelessCaptureSession::decoder_switch_status() const noexcept {
    // The wireless host publishes decoded I420/NV12 frames over IPC. Its
    // decoder is outside this process, so this session must not report an
    // indeterminate hardware path forever or claim a software implementation
    // that it cannot inspect.
    return {
        preferences_.decoder_preference,
        preferences_.decoder_preference,
        1,
        1,
        DecoderSwitchPhase::Applied,
        DecoderRuntimeMode::External,
    };
}

void WirelessCaptureSession::request_display_orientation(bool) noexcept {}

} // namespace iPhoneMirror::capture
