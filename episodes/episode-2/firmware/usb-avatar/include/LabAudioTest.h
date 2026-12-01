// Goal: Coordinate the firmware's WAV audio test.
// Responsibilities: Validate SD files or ephemeral speech, manage playback and expose master volume.
// How it works:
// 1. File names and WAV data are checked against supported bounds and format.
// 2. Admitted files may wait for an expression start signal; uploads play normally.
// 3. Playback and cleanup state are tracked for callers.
#pragma once

#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include "LabRemoteLog.h"

namespace lab {

constexpr uint8_t kDefaultSpeakerVolume = 160;

inline bool audioTestFilename(const char* name) {
    if (!name) return false;
    const size_t length = strlen(name);
    if (length < 5 || length > 64 || strcmp(name + length - 4, ".wav") || strstr(name, ".."))
        return false;
    for (size_t i = 0; i < length - 4; ++i) {
        const char c = name[i];
        if (!((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') ||
              (c >= '0' && c <= '9') || c == '_' || c == '-' || c == '.')) return false;
    }
    return name[0] != '.';
}

constexpr size_t kAudioFileLimit = 16;
constexpr size_t kSdWavLimit = 1536 * 1024;
constexpr size_t kAudioEntryLimit = 64;

struct AudioFileList {
    char names[kAudioFileLimit][65]{};
    size_t count = 0;
    size_t inspected = 0;
    bool truncated = false;
    const char* error = nullptr;

    bool add(const char* name, bool directory) {
        if (inspected == kAudioEntryLimit) { truncated = true; return false; }
        ++inspected;
        if (!directory && audioTestFilename(name)) {
            if (count == kAudioFileLimit) { truncated = true; return false; }
            strcpy(names[count++], name);
        }
        return true;
    }
};

inline uint16_t audioLe16(const uint8_t* p) {
    return static_cast<uint16_t>(p[0] | (static_cast<uint16_t>(p[1]) << 8));
}
inline uint32_t audioLe32(const uint8_t* p) {
    return static_cast<uint32_t>(p[0]) | (static_cast<uint32_t>(p[1]) << 8) |
        (static_cast<uint32_t>(p[2]) << 16) | (static_cast<uint32_t>(p[3]) << 24);
}
inline bool audioTestWav(const uint8_t* data, size_t size) {
    if (!data || size < 48 || size > kSdWavLimit ||
        memcmp(data, "RIFF", 4) || audioLe32(data + 4) != size - 8 ||
        memcmp(data + 8, "WAVEfmt ", 8) || audioLe32(data + 16) != 16 ||
        audioLe16(data + 20) != 1 || audioLe16(data + 22) != 2 ||
        audioLe32(data + 24) != 44100 || audioLe32(data + 28) != 176400 ||
        audioLe16(data + 32) != 4 || audioLe16(data + 34) != 16 ||
        memcmp(data + 36, "data", 4)) return false;
    const uint32_t bytes = audioLe32(data + 40);
    return bytes && bytes % 4 == 0 && bytes == size - 44;
}

constexpr size_t kSpeechWavLimit = 24000 * 2 * 30 + 44;
inline bool speechWav(const uint8_t* data, size_t size) {
    return data && size >= 46 && size <= kSpeechWavLimit && size % 2 == 0 &&
        !memcmp(data, "RIFF", 4) && audioLe32(data + 4) == size - 8 &&
        !memcmp(data + 8, "WAVEfmt ", 8) && audioLe32(data + 16) == 16 &&
        audioLe16(data + 20) == 1 && audioLe16(data + 22) == 1 &&
        audioLe32(data + 24) == 24000 && audioLe32(data + 28) == 48000 &&
        audioLe16(data + 32) == 2 && audioLe16(data + 34) == 16 &&
        !memcmp(data + 36, "data", 4) && audioLe32(data + 40) == size - 44;
}

class AudioTestBackend {
public:
    virtual ~AudioTestBackend() = default;
    virtual bool load(const char* name) = 0;
    virtual bool loaded(uint8_t*& data, size_t& size, const char*& error) = 0;
    virtual void cancelLoad() = 0;
    virtual void release(uint8_t* data) = 0;
    virtual bool busy() const = 0;
    virtual bool play(const uint8_t* data, size_t size) = 0;
    virtual bool released() const = 0;
    virtual void settleCanceled() = 0;
    virtual bool startFileList() { return false; }
    virtual bool fileListRunning() const { return false; }
    virtual bool takeFileList(AudioFileList&) { return false; }
    virtual uint8_t* allocateUpload(size_t) { return nullptr; }
    virtual bool startUploadTask(void (*)(void*), void*) { return false; }
    virtual void finishUploadTask() {}
    virtual void stopPlayback() {}
    virtual uint8_t volume() const { return kDefaultSpeakerVolume; }
    virtual void setVolume(uint8_t) {}
};

// All methods except the speaker's release callback are called under Device::mutex.
class AudioTest {
public:
    explicit AudioTest(AudioTestBackend& backend) : backend(backend) {}
    RemoteLog* log = nullptr;

    bool active() const {
        return state == Queued || state == Loading || state == CancelingLoad ||
            state == Prepared || state == Playing || state == Canceling;
    }
    const char* stateName() const {
        switch (state) {
            case Queued: return "queued";
            case Loading: return "loading";
            case Prepared: return "loading";
            case CancelingLoad: return "canceling";
            case Playing: return "playing";
            case Canceling: return "canceling";
            case Complete: return "completed";
            case Canceled: return "canceled";
            case Failed: return "failed";
            default: return "idle";
        }
    }
    const char* error() const { return lastError; }
    uint32_t id() const { return requestId; }
    bool failed() const { return state == Failed; }
    bool prepared() const { return state == Prepared; }
    bool playing() const { return state == Playing; }
    void allowStart(uint32_t id) { if (id == requestId) deferredStart = false; }
    bool speechPlaying() const { return uploaded && state == Playing; }
    bool resourceBusy() const { return uploadInFlight || active() || backend.fileListRunning() || backend.busy(); }
    bool startFileList() { return backend.startFileList(); }
    bool fileListRunning() const { return backend.fileListRunning(); }
    bool takeFileList(AudioFileList& result) { return backend.takeFileList(result); }
    bool speakerBusy() const { return backend.busy(); }
    uint8_t volume() const { return backend.volume(); }
    void setVolume(uint8_t value) { backend.setVolume(value); }

    void logRejection(const char* value, const char* reason, uint32_t now) {
        if (!log) return;
        char line[192];
        const int n = snprintf(line, sizeof(line), "[%lu] AUDIO_TEST ERROR file=%s error=%s",
            static_cast<unsigned long>(now), value, reason);
        if (n > 0 && static_cast<size_t>(n) < sizeof(line)) log->append(line, static_cast<size_t>(n));
        else log->lose();
    }

    const char* request(const char* value, bool quiet, uint32_t now, bool holdStart = false) {
        if (!audioTestFilename(value)) return "invalid_filename";
        if (quiet) return "quiet";
        if (uploadInFlight || active() || backend.busy()) return "audio_busy";
        if (requestId == UINT32_MAX) return "audio_ids_exhausted";
        ++requestId;
        strcpy(filename, value);
        lastError = nullptr;
        deferredStart = holdStart;
        state = Queued;
        event(now, "REQUEST");
        return nullptr;
    }

    const char* beginUpload(bool quiet, uint32_t now) {
        if (quiet) return "quiet";
        if (resourceBusy()) return "audio_busy";
        if (requestId == UINT32_MAX) return "audio_ids_exhausted";
        ++requestId;
        strcpy(filename, "voice");
        lastError = nullptr;
        deferredStart = false;
        uploadInFlight = true;
        state = Queued;
        event(now, "UPLOAD");
        return nullptr;
    }
    bool acceptingUpload(uint32_t id) const { return uploadInFlight && requestId == id && state == Queued; }
    uint8_t* allocateUpload(size_t size) { return backend.allocateUpload(size); }
    bool startUploadTask(void (*entry)(void*), void* context) { return backend.startUploadTask(entry, context); }
    void finishUploadTask() { backend.finishUploadTask(); }
    void abortUpload(uint32_t id, uint32_t now) {
        if (requestId != id) return;
        uploadInFlight = false;
        if (state == Queued) fail(now, "upload_failed");
    }
    bool finishUpload(uint8_t* data, size_t size, uint32_t id, uint32_t now) {
        if (!acceptingUpload(id) || !speechWav(data, size)) { abortUpload(id, now); return false; }
        bytes = data;
        length = size;
        uploaded = true;
        uploadInFlight = false;
        return true;
    }
    void requestCancel(uint32_t now) {
        if (state == Playing) stopPending = true;
        cancel(now);
    }

    void cancel(uint32_t now) {
        if (!active()) return;
        if (state == Loading || state == CancelingLoad) {
            backend.cancelLoad();
            state = CancelingLoad;
            return;
        }
        if (state == Playing || state == Canceling) {
            state = Canceling;
            return;
        }
        cleanup();
        state = Canceled;
        event(now, "CANCELED");
    }

    void tick(uint32_t now) {
        if (stopPending) { backend.stopPlayback(); stopPending = false; }
        if (state == Queued) {
            if (uploadInFlight) return;
            if (backend.busy()) return fail(now, "audio_busy");
            if (uploaded) {
                if (!backend.play(bytes, length)) return fail(now, "playback_failed");
                state = Playing;
                event(now, "START");
            } else {
                if (!backend.load(filename)) return fail(now, "audio_task_unavailable");
                state = Loading;
                event(now, "LOADING");
            }
        }
        if (state == Loading || state == CancelingLoad) {
            const char* loadError = nullptr;
            if (!backend.loaded(bytes, length, loadError)) return;
            if (state == CancelingLoad) {
                cleanup();
                state = Canceled;
                event(now, "CANCELED");
                return;
            }
            if (loadError) return fail(now, loadError);
            if (!audioTestWav(bytes, length)) return fail(now, "wav_unsupported");
            state = Prepared;
        }
        if (state == Prepared && !deferredStart) {
            if (backend.busy()) return fail(now, "audio_busy");
            if (!backend.play(bytes, length)) return fail(now, "playback_failed");
            state = Playing;
            event(now, "START");
        }
        if (state == Playing && !backend.busy() && backend.released()) {
            cleanup();
            state = Complete;
            event(now, "COMPLETE");
        } else if (state == Canceling && !backend.busy()) {
            if (!backend.released()) backend.settleCanceled();
            cleanup();
            state = Canceled;
            event(now, "CANCELED");
        }
    }

private:
    enum State { Idle, Queued, Loading, Prepared, CancelingLoad, Playing, Canceling, Complete, Canceled, Failed } state = Idle;
    AudioTestBackend& backend;
    char filename[65]{};
    uint8_t* bytes = nullptr;
    size_t length = 0;
    uint32_t requestId = 0;
    const char* lastError = nullptr;
    bool uploadInFlight = false, uploaded = false, stopPending = false;
    bool deferredStart = false;

    void cleanup() {
        if (bytes) backend.release(bytes);
        bytes = nullptr;
        length = 0;
        uploaded = false;
    }
    void fail(uint32_t now, const char* reason) {
        cleanup();
        state = Failed;
        lastError = reason;
        event(now, "ERROR");
    }
    void event(uint32_t now, const char* what) {
        if (!log) return;
        char line[192];
        const int n = snprintf(line, sizeof(line), "[%lu] AUDIO_TEST %s id=%lu file=%s%s%s",
            static_cast<unsigned long>(now), what, static_cast<unsigned long>(requestId), filename,
            lastError ? " error=" : "", lastError ? lastError : "");
        if (n > 0 && static_cast<size_t>(n) < sizeof(line)) log->append(line, static_cast<size_t>(n));
        else log->lose();
    }
};

} // namespace lab
