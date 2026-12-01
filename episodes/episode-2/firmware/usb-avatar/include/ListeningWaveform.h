// Goal: Map microphone amplitude to the approved listening waveform.
// Responsibilities: Bound display geometry and keep silence visually minimal.
// How it works: Convert the published mean square to RMS and scale four bars.
#pragma once

#include <cmath>
#include <stdint.h>

namespace lab {

inline constexpr int kListeningWaveX = 240, kListeningWaveY = 90;
inline constexpr int kListeningWaveWidth = 48, kListeningWaveHeight = 62;
inline constexpr int kListeningWaveCenterY = 122, kListeningBarWidth = 5;
inline constexpr uint16_t kListeningWaveColor = 0x365F;
inline constexpr uint32_t kListeningWaveIntervalMs = 50;

inline uint8_t listeningWavePeak(uint32_t meanSquare) {
    const float rms = std::sqrt(static_cast<float>(meanSquare));
    const float bounded = rms < 4000.0f ? rms : 4000.0f;
    return static_cast<uint8_t>(4 + bounded * 24.0f / 4000.0f + 0.5f);
}

inline uint8_t listeningWaveBar(uint8_t peak, unsigned index) {
    const unsigned factor = index == 0 ? 2 : index == 2 ? 5 : 3;
    return static_cast<uint8_t>(4 + (peak - 4) * factor / 5);
}

} // namespace lab
