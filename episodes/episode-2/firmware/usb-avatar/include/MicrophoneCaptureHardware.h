// Goal: Provide the CoreS3 microphone and shared-I2S operations.
// Responsibilities: Configure the pinned microphone path only on request,
// lease bounded PSRAM, and restore the speaker without claiming uncertain cleanup.
// How it works:
// 1. A capture suspends the idle speaker and uses M5Unified's checked codec callback.
// 2. M5Unified records one finite PCM16 buffer and signals its completion.
// 3. Cleanup stops the microphone, resets the codec, and resumes the speaker.
#pragma once

#include <M5Unified.h>
#include <esp_heap_caps.h>
#include "MicrophoneCapture.h"

namespace lab {

class MicrophoneCaptureHardware final : public MicrophoneCaptureBackend {
public:
    bool supported() const override {
        const auto board = M5.getBoard();
        return board == m5::board_t::board_M5StackCoreS3 ||
            board == m5::board_t::board_M5StackChan;
    }

    int16_t* allocate(size_t bytes) override {
        if (!bytes || bytes > kMicrophoneMaximumBytes) return nullptr;
        return static_cast<int16_t*>(heap_caps_malloc(bytes, MALLOC_CAP_SPIRAM | MALLOC_CAP_8BIT));
    }

    void release(int16_t* samples) override {
        if (samples) heap_caps_free(samples);
    }

    const char* begin(int16_t* samples, size_t sampleCount, uint32_t sampleRate,
                      Completion completion, void* context) override {
        if (!supported()) return "microphone_unavailable";
        if (!samples || !sampleCount || sampleCount > kMicrophoneMaximumSamples ||
            sampleRate != kMicrophoneSampleRate || !completion)
            return "invalid_microphone_request";
        auto config = M5.Mic.config();
        if (config.pin_mck != GPIO_NUM_0 || config.pin_bck != GPIO_NUM_34 ||
            config.pin_ws != GPIO_NUM_33 || config.pin_data_in != GPIO_NUM_14 ||
            config.i2s_port != I2S_NUM_1)
            return "microphone_unavailable";
        if (M5.Mic.isRunning() || !M5.Speaker.isRunning() || M5.Speaker.isPlaying())
            return "audio_busy";

        M5.Speaker.end();
        speakerSuspended = true;
        if (M5.Speaker.isRunning()) return "speaker_cleanup_unknown";

        config.sample_rate = sampleRate;
        M5.Mic.config(config);
        captureSamples = samples;
        captureSampleCount = sampleCount;
        capturedSampleCount = 0;
        captureSampleRate = sampleRate;
        captureCompletion = completion;
        captureContext = context;
        M5.Mic.setBufferReleaseCallback(this, bufferReleased);
        callbackInstalled = true;

        M5.netbotResetMicResults();
        micAttempted = true;
        if (!M5.Mic.begin())
            return M5.netbotMicEnableOk() ? "microphone_init_failed" : "microphone_codec_init_failed";
        micStarted = true;
        const size_t firstChunk = sampleCount < kMicrophoneChunkSamples ?
            sampleCount : kMicrophoneChunkSamples;
        if (!M5.Mic.record(samples, firstChunk, sampleRate, false))
            return "microphone_record_failed";
        capturedSampleCount = 0;
        return nullptr;
    }

    const char* end(bool& uncertain) override {
        uncertain = false;
        if (micStarted || M5.Mic.isRunning()) {
            M5.Mic.end();
            if (M5.Mic.isRunning()) {
                uncertain = true;
                return "microphone_cleanup_unknown";
            }
            micStarted = false;
        }
        if (callbackInstalled) {
            M5.Mic.setBufferReleaseCallback(nullptr, nullptr);
            callbackInstalled = false;
        }
        if (micAttempted && !M5.netbotMicDisableOk()) {
            uncertain = true;
            return "microphone_codec_cleanup_unknown";
        }
        micAttempted = false;
        if (speakerSuspended) {
            M5.Speaker.begin();
            if (!M5.Speaker.isRunning()) {
                uncertain = true;
                return "speaker_resume_unknown";
            }
            speakerSuspended = false;
        }
        captureSamples = nullptr;
        captureSampleCount = capturedSampleCount = 0;
        captureCompletion = nullptr;
        captureContext = nullptr;
        return nullptr;
    }

    uint32_t nowMs() const override { return millis(); }
    void waitMs(uint32_t durationMs) override { vTaskDelay(pdMS_TO_TICKS(durationMs)); }

private:
    static void bufferReleased(void* context, void* data, size_t sampleCount) {
        auto& self = *static_cast<MicrophoneCaptureHardware*>(context);
        if (!self.captureSamples || !self.captureCompletion || !sampleCount ||
            data != self.captureSamples + self.capturedSampleCount ||
            sampleCount > self.captureSampleCount - self.capturedSampleCount) {
            if (self.captureCompletion) self.captureCompletion(self.captureContext, nullptr, 0);
            return;
        }

        self.capturedSampleCount += sampleCount;
        const bool continueCapture = self.captureCompletion(
            self.captureContext, data, sampleCount);
        if (!continueCapture) return;
        if (self.capturedSampleCount >= self.captureSampleCount) {
            self.captureCompletion(self.captureContext, nullptr, 0);
            return;
        }

        const size_t remaining = self.captureSampleCount - self.capturedSampleCount;
        const size_t nextChunk = remaining < kMicrophoneChunkSamples ?
            remaining : kMicrophoneChunkSamples;
        if (!M5.Mic.record(self.captureSamples + self.capturedSampleCount,
                           nextChunk, self.captureSampleRate, false))
            self.captureCompletion(self.captureContext, nullptr, 0);
    }

    bool speakerSuspended = false;
    bool callbackInstalled = false;
    bool micAttempted = false;
    bool micStarted = false;
    int16_t* captureSamples = nullptr;
    size_t captureSampleCount = 0, capturedSampleCount = 0;
    uint32_t captureSampleRate = 0;
    Completion captureCompletion = nullptr;
    void* captureContext = nullptr;
};

inline bool launchMicrophoneTask(void (*job)(void*), void* context) {
    return xTaskCreate(job, "microphone-capture", 8192, context, 1, nullptr) == pdPASS;
}

inline void finishMicrophoneTask() { vTaskDelete(nullptr); }

} // namespace lab
