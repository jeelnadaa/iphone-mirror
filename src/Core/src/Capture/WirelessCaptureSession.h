#pragma once

#include "Capture/ICaptureSession.h"
#include "Capture/WirelessReceiverHub.h"

#include <memory>
#include <mutex>
#include <optional>
#include <string>

namespace iPhoneMirror::capture {

// im_external_session_push kinds. 1 and 5-8 carry I420 frames, 2 carries
// 48 kHz s16 PCM (width = rate, height = channels). 9 and 10 carry
// compressed H.264 in Annex-B, as sent by the scrcpy server on Android:
//   9  config packet (SPS/PPS); width/height = stream size from codec meta
//   10 one access unit
inline constexpr std::uint32_t ExternalKindH264Config = 9;
inline constexpr std::uint32_t ExternalKindH264AccessUnit = 10;

class WirelessCaptureSession final : public ICaptureSession {
public:
    WirelessCaptureSession(std::shared_ptr<WirelessReceiverHub> receiver,
        std::wstring device_id, CapturePreferences preferences);
    WirelessCaptureSession(std::wstring device_id, CapturePreferences preferences);
    bool publish_external(std::uint32_t kind, std::uint32_t width,
        std::uint32_t height, std::span<const std::uint8_t> payload);
    void external_state(bool active);
    ~WirelessCaptureSession() override;
    WirelessCaptureSession(const WirelessCaptureSession&) = delete;
    WirelessCaptureSession& operator=(const WirelessCaptureSession&) = delete;

    void start();
    void stop() noexcept override;
    [[nodiscard]] Snapshot snapshot() const override;
    [[nodiscard]] std::int64_t latest_frame_timestamp() const override;
    [[nodiscard]] std::shared_ptr<const media::DecodedFrame> latest_frame() const override;
    [[nodiscard]] std::shared_ptr<const media::DecodedFrame> next_render_frame() override;
    [[nodiscard]] std::shared_ptr<const AudioPacket> next_audio_packet(
        std::uint64_t after_sequence) const override;
    void set_audio_enabled(bool enabled) noexcept override;
    void set_audio_volume(float volume) noexcept override;
    void set_audio_playback_preferences(std::uint32_t buffer, bool sync) override;
    void set_target_fps(std::uint32_t target_fps) noexcept override;
    [[nodiscard]] std::uint32_t target_fps() const noexcept override;
    void set_decoder_preference(media::DecoderPreference preference) noexcept override;
    [[nodiscard]] DecoderSwitchStatus decoder_switch_status() const noexcept override;
    void request_display_orientation(bool landscape) noexcept override;

private:
    std::shared_ptr<WirelessReceiverHub> receiver_;
    std::shared_ptr<WirelessClientStream> stream_;
    std::wstring device_id_;
    CapturePreferences preferences_;
    bool external_{};
    std::atomic_bool external_active_{true};

    // Compressed external video (Android over ADB/scrcpy): decoded in-process
    // by the hardware-preferred Media Foundation decoder.
    bool publish_compressed(std::uint32_t kind, std::uint32_t width,
        std::uint32_t height, std::span<const std::uint8_t> payload);
    std::mutex compressed_mutex_;
    std::unique_ptr<media::MediaFoundationVideoDecoder> compressed_decoder_;
    std::optional<coremedia::FormatDescription> compressed_format_;
    std::int64_t compressed_timestamp_{};
    std::uint64_t compressed_rejected_{};
};

} // namespace iPhoneMirror::capture
