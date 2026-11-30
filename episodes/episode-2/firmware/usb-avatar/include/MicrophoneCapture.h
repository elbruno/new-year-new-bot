// Goal: Coordinate one explicitly requested, bounded microphone capture.
// Responsibilities: Correlate boot-scoped requests, own transient PCM, and
// retain uncertain hardware or download ownership without replay; publish the
// latest Smart Capture block energy for local display only.
// How it works:
// 1. A validated request allocates one bounded buffer and launches a worker.
// 2. The worker records finite PCM, observes cancellation, and settles hardware.
// 3. Matching completed data is leased for download and never written to storage.
#pragma once

#include <atomic>
#include <mutex>
#include <stdint.h>
#include <stdlib.h>

namespace lab {

constexpr uint32_t kMicrophoneSampleRate = 16000;
constexpr uint32_t kMicrophoneDefaultDurationMs = 3000;
constexpr uint32_t kMicrophoneMaximumDurationMs = 15000;
constexpr uint32_t kMicrophoneChunkDurationMs = 20;
constexpr uint32_t kMicrophoneSmartSilenceDurationMs = 1500;
constexpr uint32_t kMicrophoneSmartInitialSilenceTimeoutMs = 5000;
constexpr uint32_t kMicrophoneSmartSpeechStartRmsThreshold = 400;
constexpr uint32_t kMicrophoneSmartSpeechContinuationRmsThreshold = 250;
constexpr uint32_t kMicrophoneSmartStartWindowBlocks = 10;
constexpr uint32_t kMicrophoneSmartStartRequiredBlocks = 3;
constexpr size_t kMicrophoneChunkSamples =
    static_cast<size_t>(kMicrophoneSampleRate) * kMicrophoneChunkDurationMs / 1000;
constexpr size_t kMicrophoneMaximumSamples =
    static_cast<size_t>(kMicrophoneSampleRate) * kMicrophoneMaximumDurationMs / 1000;
constexpr size_t kMicrophoneMaximumBytes = kMicrophoneMaximumSamples * sizeof(int16_t);
constexpr size_t kMicrophoneSmartSilenceSamples =
    static_cast<size_t>(kMicrophoneSampleRate) * kMicrophoneSmartSilenceDurationMs / 1000;
constexpr size_t kMicrophoneSmartInitialSilenceSamples =
    static_cast<size_t>(kMicrophoneSampleRate) * kMicrophoneSmartInitialSilenceTimeoutMs / 1000;
static_assert(kMicrophoneMaximumBytes == 480000);
static_assert(kMicrophoneChunkSamples == 320);
static_assert(kMicrophoneSmartStartWindowBlocks * kMicrophoneChunkDurationMs == 200);
static_assert(kMicrophoneSmartStartRequiredBlocks <= kMicrophoneSmartStartWindowBlocks);

struct MicrophoneCaptureSnapshot {
    uint32_t bootId = 0;
    uint32_t requestId = 0;
    uint32_t durationMs = 0;
    uint32_t actualDurationMs = 0;
    uint32_t byteLength = 0;
    const char* state = "idle";
    const char* error = nullptr;
    const char* mode = "none";
    const char* activation = "none";
    bool speechDetected = false;
    bool downloadAvailable = false;
};

struct MicrophoneCaptureAdmission {
    int code = 409;
    const char* error = "microphone_busy";
    MicrophoneCaptureSnapshot snapshot{};
};

class MicrophoneCaptureBackend {
public:
    using Completion = bool (*)(void*, void*, size_t);
    virtual ~MicrophoneCaptureBackend() = default;
    virtual bool supported() const = 0;
    virtual int16_t* allocate(size_t bytes) = 0;
    virtual void release(int16_t* samples) = 0;
    virtual const char* begin(int16_t* samples, size_t sampleCount, uint32_t sampleRate,
                              Completion completion, void* context) = 0;
    virtual const char* end(bool& uncertain) = 0;
    virtual uint32_t nowMs() const = 0;
    virtual void waitMs(uint32_t durationMs) = 0;
};

class MicrophoneCapture {
public:
    using Launch = bool (*)(void (*)(void*), void*);
    using Finish = void (*)();

    MicrophoneCapture(MicrophoneCaptureBackend& backend, Launch launch, Finish finish = nullptr)
        : backend(backend), launch(launch), finish(finish) {}

    ~MicrophoneCapture() {
        if (samples && !resourceBusy() && !downloadHeld) backend.release(samples);
    }

    bool initialize(uint32_t boot) {
        std::lock_guard<std::mutex> lock(mutex);
        if (!boot || bootId) return false;
        bootId = boot;
        return true;
    }

    MicrophoneCaptureAdmission start(uint32_t boot, uint32_t request, uint32_t durationMs,
                                     bool quiet, bool otherAudioBusy) {
        std::unique_lock<std::mutex> lock(mutex);
        return startLocked(lock, boot, request, durationMs, CaptureMode::Fixed,
            CaptureActivation::Remote, quiet, otherAudioBusy);
    }

    MicrophoneCaptureAdmission startSmart(uint32_t boot, uint32_t request,
                                          bool quiet, bool otherAudioBusy) {
        std::unique_lock<std::mutex> lock(mutex);
        return startLocked(lock, boot, request, kMicrophoneMaximumDurationMs,
            CaptureMode::Smart, CaptureActivation::Remote, quiet, otherAudioBusy);
    }

    MicrophoneCaptureAdmission startLocalSmart(uint32_t boot, bool quiet, bool otherAudioBusy) {
        std::unique_lock<std::mutex> lock(mutex);
        if (lastRequestId == UINT32_MAX)
            return reject(409, "microphone_request_exhausted");
        return startLocked(lock, boot, lastRequestId + 1, kMicrophoneMaximumDurationMs,
            CaptureMode::Smart, CaptureActivation::Local, quiet, otherAudioBusy);
    }

    MicrophoneCaptureAdmission prepareLocalSmart(uint32_t boot, bool quiet, bool otherAudioBusy) {
        std::unique_lock<std::mutex> lock(mutex);
        if (lastRequestId == UINT32_MAX)
            return reject(409, "microphone_request_exhausted");
        return startLocked(lock, boot, lastRequestId + 1, kMicrophoneMaximumDurationMs,
            CaptureMode::Smart, CaptureActivation::Local, quiet, otherAudioBusy, true);
    }

    bool launchPrepared() {
        std::unique_lock<std::mutex> lock(mutex);
        if (state != State::Preparing) return false;
        state = State::Queued;
        if (launch && launch(worker, this)) return true;
        state = State::Failed;
        error = "microphone_task_unavailable";
        releaseCaptureLocked();
        return false;
    }

    void failPrepared(const char* reason) {
        std::lock_guard<std::mutex> lock(mutex);
        if (state != State::Preparing) return;
        state = State::Failed;
        error = reason;
        releaseCaptureLocked();
    }

    MicrophoneCaptureAdmission cancel(uint32_t boot, uint32_t request) {
        std::lock_guard<std::mutex> lock(mutex);
        if (!boot || !request) return reject(400, "invalid_microphone_identity");
        if (boot != bootId) return reject(409, "boot_changed");
        if (request != lastRequestId) return reject(409, "microphone_identity_changed");
        if (latched) return reject(409, "microphone_cleanup_unknown");
        if (!activeLocked()) return reject(409, "microphone_not_active");
        if (state == State::Preparing) {
            releaseCaptureLocked();
            state = State::Canceled;
        } else {
            cancelRequested.store(true, std::memory_order_release);
            state = State::Canceling;
        }
        return {202, nullptr, snapshotLocked()};
    }

    void cancelActive() {
        std::lock_guard<std::mutex> lock(mutex);
        if (!activeLocked()) return;
        if (state == State::Preparing) {
            releaseCaptureLocked();
            state = State::Canceled;
        } else {
            cancelRequested.store(true, std::memory_order_release);
            state = State::Canceling;
        }
    }

    bool snapshot(uint32_t boot, uint32_t request, bool requireIdentity,
                  MicrophoneCaptureSnapshot& output) {
        std::lock_guard<std::mutex> lock(mutex);
        if (!bootId || (requireIdentity && (boot != bootId || request != lastRequestId)))
            return false;
        output = snapshotLocked();
        return true;
    }

    bool latestSmartMeanSquare(uint32_t boot, uint32_t request, uint32_t& output) const {
        std::lock_guard<std::mutex> lock(mutex);
        if (boot != bootId || request != lastRequestId || mode != CaptureMode::Smart ||
            (state != State::Listening && state != State::SpeechDetected))
            return false;
        output = latestMeanSquare.load(std::memory_order_acquire);
        return true;
    }

    bool holdPcm(uint32_t boot, uint32_t request, const uint8_t*& bytes, size_t& length) {
        std::lock_guard<std::mutex> lock(mutex);
        if (boot != bootId || request != lastRequestId || !request || latched ||
            state != State::Completed || !samples || downloadHeld || downloadLatched)
            return false;
        if (!byteLength || byteLength > kMicrophoneMaximumBytes) return false;
        bytes = reinterpret_cast<const uint8_t*>(samples);
        length = byteLength;
        downloadHeld = true;
        return true;
    }

    bool releasePcm(bool complete) {
        std::lock_guard<std::mutex> lock(mutex);
        if (!downloadHeld) return false;
        if (complete) downloadHeld = false;
        else downloadLatched = true;
        return true;
    }

    bool active() const {
        std::lock_guard<std::mutex> lock(mutex);
        return activeLocked();
    }
    bool preparing() const {
        std::lock_guard<std::mutex> lock(mutex);
        return state == State::Preparing;
    }
    bool recordingIndicator() const {
        std::lock_guard<std::mutex> lock(mutex);
        return state == State::Starting || state == State::Listening ||
            state == State::SpeechDetected || state == State::Recording ||
            state == State::Canceling || state == State::Stopping;
    }
    bool resourceBusy() const {
        std::lock_guard<std::mutex> lock(mutex);
        return activeLocked() || latched;
    }

    bool startTask(void (*job)(void*), void* context) { return launch && launch(job, context); }
    void finishTask() { if (finish) finish(); }

private:
    enum class CaptureMode : uint8_t { Fixed, Smart };
    enum class CaptureActivation : uint8_t { Remote, Local };
    enum class State : uint8_t { Idle, Preparing, Queued, Starting, Recording, Listening,
        SpeechDetected, Canceling, Stopping, Completed, NoSpeech, Canceled, Failed, Uncertain };
    static constexpr uint32_t kCaptureCleanupAllowanceMs = 2000;

    MicrophoneCaptureBackend& backend;
    Launch launch;
    Finish finish;
    mutable std::mutex mutex;
    std::atomic<bool> cancelRequested{false}, callbackSeen{false}, callbackInvalid{false};
    std::atomic<bool> speechDetected{false}, noSpeech{false};
    std::atomic<uint32_t> latestMeanSquare{0};
    std::atomic<size_t> capturedSamples{0}, trailingSilenceSamples{0};
    uint16_t speechStartWindow = 0;
    uint8_t speechStartCount = 0;
    uint32_t bootId = 0, lastRequestId = 0, requestBoot = 0, duration = 0, byteLength = 0;
    size_t byteCapacity = 0, targetSamples = 0;
    int16_t* samples = nullptr;
    CaptureMode mode = CaptureMode::Fixed;
    CaptureActivation activation = CaptureActivation::Remote;
    State state = State::Idle;
    const char* error = nullptr;
    bool latched = false, downloadHeld = false, downloadLatched = false;

    MicrophoneCaptureAdmission startLocked(std::unique_lock<std::mutex>& lock,
        uint32_t boot, uint32_t request, uint32_t durationMs, CaptureMode captureMode,
        CaptureActivation captureActivation, bool quiet, bool otherAudioBusy, bool deferred = false) {
        if (!boot || !request) return reject(400, "invalid_microphone_identity");
        if (!bootId || boot != bootId) return reject(409, "boot_changed");
        if (durationMs == 0 || durationMs > kMicrophoneMaximumDurationMs)
            return reject(400, "invalid_microphone_duration");
        if (quiet) return reject(409, "quiet");
        if (otherAudioBusy || activeLocked()) return reject(409, "audio_busy");
        if (latched) return reject(409, "microphone_cleanup_unknown");
        if (downloadHeld || downloadLatched) return reject(409, "microphone_download_busy");
        if (!backend.supported()) return reject(503, "microphone_unavailable");
        if (lastRequestId == UINT32_MAX || request != lastRequestId + 1)
            return reject(409, request <= lastRequestId ? "microphone_request_used" :
                "microphone_request_out_of_order");

        const bool discardedCapture = samples != nullptr;
        releaseCaptureLocked();
        const size_t sampleCount = static_cast<size_t>(durationMs) * kMicrophoneSampleRate / 1000;
        const size_t byteCount = sampleCount * sizeof(int16_t);
        samples = backend.allocate(byteCount);
        if (!samples) {
            if (discardedCapture) {
                state = State::Failed;
                error = "microphone_memory_unavailable";
            }
            return reject(503, "microphone_memory_unavailable");
        }

        lastRequestId = request;
        duration = durationMs;
        byteCapacity = byteCount;
        targetSamples = sampleCount;
        byteLength = 0;
        capturedSamples.store(0, std::memory_order_relaxed);
        latestMeanSquare.store(0, std::memory_order_relaxed);
        trailingSilenceSamples.store(0, std::memory_order_relaxed);
        speechStartWindow = 0;
        speechStartCount = 0;
        speechDetected.store(false, std::memory_order_relaxed);
        noSpeech.store(false, std::memory_order_relaxed);
        mode = captureMode;
        activation = captureActivation;
        error = nullptr;
        requestBoot = boot;
        callbackSeen.store(false, std::memory_order_relaxed);
        callbackInvalid.store(false, std::memory_order_relaxed);
        cancelRequested.store(false, std::memory_order_relaxed);
        state = deferred ? State::Preparing : State::Queued;
        const MicrophoneCaptureSnapshot accepted = snapshotLocked();
        if (deferred) return {202, nullptr, accepted};
        lock.unlock();

        if (launch && launch(worker, this))
            return {202, nullptr, accepted};

        lock.lock();
        state = State::Failed;
        error = "microphone_task_unavailable";
        backend.release(samples);
        samples = nullptr;
        byteCapacity = 0;
        const auto failed = snapshotLocked();
        return {503, error, failed};
    }

    static const char* stateName(State value) {
        switch (value) {
            case State::Preparing: return "preparing";
            case State::Queued: return "queued";
            case State::Starting: return "starting";
            case State::Recording: return "recording";
            case State::Listening: return "listening";
            case State::SpeechDetected: return "speech_detected";
            case State::Canceling: return "canceling";
            case State::Stopping: return "stopping";
            case State::Completed: return "completed";
            case State::NoSpeech: return "no_speech";
            case State::Canceled: return "canceled";
            case State::Failed: return "failed";
            case State::Uncertain: return "uncertain";
            default: return "idle";
        }
    }

    bool activeLocked() const {
        return state == State::Preparing || state == State::Queued || state == State::Starting ||
            state == State::Recording || state == State::Listening ||
            state == State::SpeechDetected || state == State::Canceling ||
            state == State::Stopping;
    }

    const char* modeName() const { return mode == CaptureMode::Smart ? "smart" : "fixed"; }
    const char* activationName() const {
        return activation == CaptureActivation::Local ? "local" : "remote";
    }

    MicrophoneCaptureSnapshot snapshotLocked() const {
        const uint32_t actualDuration = static_cast<uint32_t>(
            capturedSamples.load(std::memory_order_acquire) * 1000 / kMicrophoneSampleRate);
        return {requestBoot ? requestBoot : bootId, lastRequestId, duration, actualDuration,
            state == State::Completed ? byteLength : 0, stateName(state), error,
            modeName(), activationName(), speechDetected.load(std::memory_order_acquire),
            state == State::Completed && samples && byteLength &&
                !latched && !downloadHeld && !downloadLatched};
    }

    MicrophoneCaptureAdmission reject(int code, const char* reason) const {
        return {code, reason, snapshotLocked()};
    }

    static bool recorded(void* context, void* data, size_t sampleCount) {
        auto& self = *static_cast<MicrophoneCapture*>(context);
        const size_t captured = self.capturedSamples.load(std::memory_order_relaxed);
        if (!data || !self.samples || data != self.samples + captured || !sampleCount ||
            sampleCount > self.targetSamples - captured) {
            self.callbackInvalid.store(true, std::memory_order_release);
            self.callbackSeen.store(true, std::memory_order_release);
            return false;
        }

        const size_t totalCaptured = captured + sampleCount;
        self.capturedSamples.store(totalCaptured, std::memory_order_release);
        bool done = totalCaptured == self.targetSamples;
        if (self.mode == CaptureMode::Smart) {
            uint64_t sumSquares = 0;
            const auto* frame = static_cast<const int16_t*>(data);
            for (size_t i = 0; i < sampleCount; ++i) {
                const int32_t sample = frame[i];
                sumSquares += static_cast<uint64_t>(sample * sample);
            }
            const uint64_t rms = sumSquares / sampleCount;
            self.latestMeanSquare.store(static_cast<uint32_t>(rms), std::memory_order_release);
            const bool alreadySpeaking = self.speechDetected.load(std::memory_order_acquire);
            const uint32_t threshold = alreadySpeaking ? kMicrophoneSmartSpeechContinuationRmsThreshold :
                kMicrophoneSmartSpeechStartRmsThreshold;
            const bool voiced = rms >= static_cast<uint64_t>(threshold) * threshold;
            if (!alreadySpeaking) {
                // Expire the oldest decision before recording this block.
                self.speechStartCount -=
                    (self.speechStartWindow >> (kMicrophoneSmartStartWindowBlocks - 1)) & 1u;
                self.speechStartWindow = static_cast<uint16_t>(
                    ((self.speechStartWindow << 1) | static_cast<unsigned>(voiced)) &
                    ((1u << kMicrophoneSmartStartWindowBlocks) - 1));
                self.speechStartCount += static_cast<uint8_t>(voiced);
                if (self.speechStartCount >= kMicrophoneSmartStartRequiredBlocks)
                    self.speechDetected.store(true, std::memory_order_release);
                else if (totalCaptured >= kMicrophoneSmartInitialSilenceSamples) {
                    done = true;
                    self.noSpeech.store(true, std::memory_order_release);
                }
            } else if (voiced) {
                self.speechDetected.store(true, std::memory_order_release);
                self.trailingSilenceSamples.store(0, std::memory_order_relaxed);
            } else {
                const size_t silence = self.trailingSilenceSamples.fetch_add(
                    sampleCount, std::memory_order_relaxed) + sampleCount;
                done = done || silence >= kMicrophoneSmartSilenceSamples;
            }
            if (totalCaptured == self.targetSamples &&
                !self.speechDetected.load(std::memory_order_acquire))
                self.noSpeech.store(true, std::memory_order_release);
        }

        done = done || self.cancelRequested.load(std::memory_order_acquire);
        if (done) self.callbackSeen.store(true, std::memory_order_release);
        return !done;
    }

    static void worker(void* context) {
        auto& self = *static_cast<MicrophoneCapture*>(context);
        self.run();
        self.finishTask();
    }

    void run() {
        int16_t* destination = nullptr;
        uint32_t captureDuration = 0;
        {
            std::lock_guard<std::mutex> lock(mutex);
            if (state != State::Queued || cancelRequested.load(std::memory_order_acquire)) {
                if (state == State::Canceling || cancelRequested.load(std::memory_order_acquire)) {
                    if (samples) backend.release(samples);
                    samples = nullptr;
                    byteCapacity = 0;
                    byteLength = 0;
                    state = State::Canceled;
                }
                return;
            }
            state = State::Starting;
            destination = samples;
            captureDuration = duration;
        }

        const size_t sampleCount = static_cast<size_t>(captureDuration) *
            kMicrophoneSampleRate / 1000;
        const char* startError = backend.begin(destination, sampleCount, kMicrophoneSampleRate,
            recorded, this);
        if (!startError) {
            std::lock_guard<std::mutex> lock(mutex);
            if (cancelRequested.load(std::memory_order_acquire)) state = State::Canceling;
            else if (mode == CaptureMode::Smart)
                state = speechDetected.load(std::memory_order_acquire) ?
                    State::SpeechDetected : State::Listening;
            else state = State::Recording;
        }

        const uint32_t started = backend.nowMs();
        const uint32_t timeout = captureDuration + kCaptureCleanupAllowanceMs;
        while (!startError && !callbackSeen.load(std::memory_order_acquire) &&
               !cancelRequested.load(std::memory_order_acquire) &&
               static_cast<uint32_t>(backend.nowMs() - started) < timeout) {
            backend.waitMs(1);
            if (mode == CaptureMode::Smart && speechDetected.load(std::memory_order_acquire)) {
                std::lock_guard<std::mutex> lock(mutex);
                if (state == State::Listening) state = State::SpeechDetected;
            }
        }

        const bool canceled = cancelRequested.load(std::memory_order_acquire);
        const bool timedOut = !startError && !callbackSeen.load(std::memory_order_acquire) && !canceled;
        {
            std::lock_guard<std::mutex> lock(mutex);
            state = State::Stopping;
        }
        bool uncertain = false;
        const char* cleanupError = backend.end(uncertain);

        std::lock_guard<std::mutex> lock(mutex);
        if (uncertain) {
            latched = true;
            state = State::Uncertain;
            error = cleanupError ? cleanupError : "microphone_cleanup_unknown";
        } else if (cleanupError) {
            state = State::Failed;
            error = cleanupError;
            releaseCaptureLocked();
        } else if (canceled) {
            state = State::Canceled;
            error = nullptr;
            releaseCaptureLocked();
        } else if (noSpeech.load(std::memory_order_acquire)) {
            state = State::NoSpeech;
            error = "microphone_no_speech";
            releaseCaptureLocked();
        } else if (startError || timedOut || callbackInvalid.load(std::memory_order_acquire)) {
            state = State::Failed;
            error = startError ? startError :
                timedOut ? "microphone_timeout" : "microphone_record_invalid";
            releaseCaptureLocked();
        } else {
            state = State::Completed;
            error = nullptr;
            byteLength = static_cast<uint32_t>(
                capturedSamples.load(std::memory_order_acquire) * sizeof(int16_t));
        }
    }

    void releaseCaptureLocked() {
        if (samples) backend.release(samples);
        samples = nullptr;
        byteCapacity = 0;
        targetSamples = 0;
        byteLength = 0;
        capturedSamples.store(0, std::memory_order_release);
        latestMeanSquare.store(0, std::memory_order_release);
        trailingSilenceSamples.store(0, std::memory_order_release);
    }
};

} // namespace lab
