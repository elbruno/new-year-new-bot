// Goal: Bound temporary conversation feedback to one microphone capture.
// Responsibilities: Correlate a capture, STOP epoch and associated playback.
// How it works: The loop advances a boot-scoped lease and retires it on expiry or completion.
#pragma once

#include <stdint.h>

namespace lab {

class ConversationInteraction {
public:
    enum class State : uint8_t { Idle, Thinking, Speaking };
    static constexpr uint32_t kThinkingLifetimeMs = 55000;

    bool begin(uint32_t boot, uint32_t capture, uint32_t latestCapture,
               uint32_t stopEpoch, uint32_t now) {
        if (!boot || !capture || capture != latestCapture || capture <= retiredCapture ||
            state_ != State::Idle) return false;
        boot_ = boot;
        capture_ = capture;
        stopEpoch_ = stopEpoch;
        startedAt_ = now;
        audio_ = 0;
        expired_ = false;
        state_ = State::Thinking;
        return true;
    }

    bool bindAudio(uint32_t boot, uint32_t capture, uint32_t audio) {
        if (!audio || !matches(boot, capture) || state_ != State::Thinking || audio_) return false;
        audio_ = audio;
        return true;
    }

    bool acceptsAudio(uint32_t boot, uint32_t capture, uint32_t now) const {
        return matches(boot, capture) && state_ == State::Thinking && !audio_ &&
            !expired(now);
    }

    const char* audioWarning(uint32_t boot, uint32_t capture, uint32_t now) {
        if (boot == boot_ && capture == capture_ && state_ == State::Thinking && expired(now)) {
            expired_ = true;
            retire();
        }
        if (acceptsAudio(boot, capture, now)) return nullptr;
        if (boot == boot_ && capture == capture_ && expired_)
            return "interaction_visual_expired";
        return "interaction_visual_unavailable";
    }

    bool finish(uint32_t boot, uint32_t capture, uint32_t latestCapture) {
        if (!boot || !capture || capture != latestCapture) return false;
        if (state_ != State::Idle && !matches(boot, capture)) return false;
        if (capture > retiredCapture) retiredCapture = capture;
        state_ = State::Idle;
        return true;
    }

    void tick(uint32_t now, uint32_t boot, uint32_t latestCapture, uint32_t stopEpoch,
              bool stopped, bool quiet, uint32_t audio, bool playing, bool terminal) {
        if (state_ == State::Idle) return;
        if (boot != boot_ || latestCapture != capture_ || stopEpoch != stopEpoch_ || stopped || quiet ||
            (state_ == State::Thinking && expired(now)) ||
            (audio_ && audio != audio_)) {
            if (state_ == State::Thinking && expired(now)) expired_ = true;
            retire();
            return;
        }
        if (!audio_) return;
        if (terminal) {
            retire();
        } else if (playing) {
            state_ = State::Speaking;
        }
    }

    State state() const { return state_; }
    uint32_t capture() const { return capture_; }

private:
    bool expired(uint32_t now) const {
        return static_cast<int32_t>(now - startedAt_) >= static_cast<int32_t>(kThinkingLifetimeMs);
    }
    bool matches(uint32_t boot, uint32_t capture) const {
        return state_ != State::Idle && boot == boot_ && capture == capture_;
    }
    void retire() {
        if (capture_ > retiredCapture) retiredCapture = capture_;
        state_ = State::Idle;
    }
    State state_ = State::Idle;
    bool expired_ = false;
    uint32_t boot_ = 0, capture_ = 0, retiredCapture = 0, stopEpoch_ = 0;
    uint32_t startedAt_ = 0, audio_ = 0;
};

} // namespace lab
