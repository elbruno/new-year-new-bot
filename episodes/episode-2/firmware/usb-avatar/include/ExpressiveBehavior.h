// Goal: Coordinate eight finite expressions without blocking the firmware loop.
// Responsibilities: Own audio and existing checked or BSP gestures until settled.
// How it works: Prepare audio and the existing motion owner, release together, cancel without return.
#pragma once

#include "LabAudioTest.h"
#include "LabMotion.h"
#include "BspMotionTest.h"

namespace lab {

enum class Behavior : uint8_t { AngryChihuahua, Happy, Dance, Dinosaur, BreakTime,
    Reminder, ImportantNotification, Celebration, None };

struct BehaviorDefinition {
    const char* id;
    const char* sound;
    uint16_t color;
    uint32_t minimumMs;
    bool happy;
};

inline const BehaviorDefinition* behaviorDefinition(Behavior value) {
    static constexpr BehaviorDefinition definitions[] = {
        {"angry-chihuahua", "pet-grumpy.wav", 0x8000, 2000, false},
        {"happy", "happy.wav", 0x07E0, 1800, true},
        {"dance", "dance.wav", 0xFFE0, 8000, true},
        {"dinosaur", "dinosaur.wav", 0xF940, 4000, false},
        {"break-time", "break-time.wav", 0x0320, 8000, true},
        {"reminder", "reminder.wav", 0x001F, 2200, true},
        {"important-notification", "important.wav", 0xFD20, 4000, false},
        {"celebration", "celebration.wav", 0xFFE0, 5000, true}
    };
    return value < Behavior::None ? &definitions[static_cast<unsigned>(value)] : nullptr;
}

inline Behavior behaviorFromId(const char* id) {
    for (unsigned i = 0; i < static_cast<unsigned>(Behavior::None); ++i)
        if (id && !strcmp(id, behaviorDefinition(static_cast<Behavior>(i))->id))
            return static_cast<Behavior>(i);
    return Behavior::None;
}

class ExpressiveBehavior {
public:
    enum class State { Idle, Queued, Preparing, Active, Canceling, Completed, Canceled, Failed };
    RemoteLog* log = nullptr;
    bool busy() const { return state_ == State::Queued || state_ == State::Preparing ||
        state_ == State::Active || state_ == State::Canceling; }
    bool visible() const { return state_ == State::Active; }
    Behavior behavior() const { return behavior_; }
    uint32_t id() const { return id_; }
    uint32_t boot() const { return boot_; }
    uint32_t startedAt() const { return startedAt_; }
    bool ownedAudioPlaying(const AudioTest& audio) const {
        return visible() && audio.id() == audioId_ && audio.playing();
    }
    void attachExternalAudio(uint32_t id) {
        if (externalAudio_ && busy()) { audioId_ = id; externalAttached_ = true; }
    }
    const char* error() const { return error_; }
    const char* motionError() const { return motionError_; }
    const char* cancellation() const { return cancellation_; }
    const char* motionSettlement() const { return motionSettlement_; }
    bool takeStopEscalation() {
        const bool requested = stopEscalation_;
        stopEscalation_ = false;
        return requested;
    }
    void setBspMotion(BspMotionTest* test, BspMotionTest::Action* pending, const bool* ready) {
        bsp_ = test; bspPending_ = pending; bspReady_ = ready;
    }
    bool ownsBspRequest(uint32_t requestId) const {
        return motionOwned_ && bspId_ && bspId_ == requestId;
    }
    const char* stateName() const {
        switch (state_) {
            case State::Queued: return "queued";
            case State::Preparing: return "queued";
            case State::Active: return "active";
            case State::Canceling: return "canceling";
            case State::Completed: return "completed";
            case State::Canceled: return "canceled";
            case State::Failed: return "failed";
            default: return "idle";
        }
    }
    const char* request(Behavior value, uint32_t boot, uint32_t epoch, bool quiet, bool occupied,
                        bool externalAudio = false, uint32_t now = 0) {
        if (!behaviorDefinition(value) || !boot) return "invalid_behavior";
        if (busy() || occupied) return "behavior_busy";
        if (quiet) return "quiet";
        if (id_ == UINT32_MAX) return "behavior_ids_exhausted";
        ++id_;
        boot_ = boot; epoch_ = epoch; behavior_ = value;
        error_ = motionError_ = nullptr;
        audioId_ = bspId_ = 0; nextPoint_ = 0;
        motionOwned_ = motionStarted_ = false;
        cancelRequested_ = stopped_ = false;
        stopEscalation_ = false;
        cancellation_ = motionSettlement_ = "not_requested";
        externalAudio_ = externalAudio;
        externalAttached_ = false;
        audioStarted_ = audioCompleted_ = motionCompleted_ = false;
        acceptedAt_ = now;
        state_ = State::Queued;
        event(now, "accepted");
        return nullptr;
    }
    bool cancel(uint32_t boot, uint32_t id) {
        if (boot != boot_ || id != id_ || !id) return false;
        if (!busy()) {
            if (!strcmp(cancellation_, "not_requested")) cancellation_ = "not_needed";
            return true;
        }
        cancelRequested_ = true;
        if (motionOwned_ && bspId_ && bsp_) bsp_->cancelRequest(bspId_);
        if (!strcmp(cancellation_, "not_requested")) cancellation_ = "accepted";
        return true;
    }
    void tick(uint32_t now, uint32_t boot, uint32_t epoch, bool stopped, bool quiet,
              bool incompatible, AudioTest& audio, MotionController& motion) {
        if (!busy()) return;
        stopped_ = stopped_ || stopped || boot != boot_ || epoch != epoch_;
        if (stopped_ && strcmp(cancellation_, "escalated_to_stop")) {
            cancellation_ = "global_stop_active";
            motionSettlement_ = "global_stop_active";
            if (motionOwned_ && bspId_ && bsp_) bsp_->stopOwnedRequest(bspId_);
        }
        if (state_ != State::Canceling && (cancelRequested_ || stopped_ || quiet || incompatible)) {
            state_ = State::Canceling;
            if (!stopped_) {
                cancellation_ = "settling";
                motionSettlement_ = motionOwned_ ? "pending" :
                    motionStarted_ ? "stationary_reported" : "not_started";
            }
            if (audioId_ && audio.id() == audioId_) audio.requestCancel(now);
            if (motionOwned_) {
                if (bspId_ && bsp_) {
                    if (stopped_) bsp_->stopOwnedRequest(bspId_);
                    else bsp_->cancelRequest(bspId_);
                }
                else if (!stopped_) motion.requestStop(now);
            }
        }
        if (state_ == State::Canceling) {
            const auto m = motion.snapshot();
            if (audioId_ && audio.id() == audioId_ && audio.resourceBusy()) return;
            if (motionOwned_ && (bspId_ ? bspBusy() :
                    (m.state == MotionState::Moving || m.state == MotionState::Stopping))) return;
            if (!stopped_ && motionOwned_) {
                const bool ownedBsp = bspId_ && bsp_ && bsp_->requestId() == bspId_;
                if (ownedBsp && bsp_->stopLatched() &&
                    (!bsp_->failure() || strcmp(bsp_->failure(), "motion_cancel_unverified"))) {
                    stopped_ = true;
                    cancellation_ = motionSettlement_ = "global_stop_active";
                } else if (bspId_ ? ownedBsp &&
                        (bsp_->state() == BspMotionTest::State::Canceled ||
                         bsp_->state() == BspMotionTest::State::Complete ||
                         (bsp_->state() == BspMotionTest::State::Rejected && !bsp_->gestureSubmitted())) :
                        m.stopResult && !strcmp(m.stopResult, "confirmed")) {
                    motionSettlement_ = !bspId_ || bsp_->gestureSubmitted() ?
                        "stationary_reported" : "not_started";
                } else {
                    motionSettlement_ = "unverified";
                    cancellation_ = "escalated_to_stop";
                    error_ = motionError_ = "motion_cancel_unverified";
                    stopEscalation_ = true;
                }
            }
            motionOwned_ = false;
            if (!stopped_ && strcmp(cancellation_, "escalated_to_stop")) cancellation_ = "settled";
            state_ = error_ ? State::Failed : State::Canceled;
            event(now, error_ ? "failed" : "canceled");
            return;
        }
        if (state_ == State::Queued) {
            startedAt_ = now;
            if (!externalAudio_) {
                if (const char* error = audio.request(behaviorDefinition(behavior_)->sound, false, now, true)) {
                    error_ = error;
                    state_ = State::Failed;
                    return;
                }
                audioId_ = audio.id();
            }
            const auto m = motion.snapshot();
            reference_ = m.position;
            motionOwned_ = m.state == MotionState::Ready && m.hasPosition &&
                !m.error && motion.checkedConfiguration() && !motion.benchOnly();
            if (!motionOwned_) {
                // Accepted 0.5.x-0.7.x gestures use NVS Home through this existing BSP path,
                // not the optional compiled checked-controller unit record.
                const bool unconfigured = m.error && !strcmp(m.error, "motion_config_required");
                if (unconfigured && bsp_ && bspPending_ && bspReady_) {
                    if (*bspReady_ && *bspPending_ == BspMotionTest::Action::None &&
                        bsp_->reserveExpression(bspAction())) {
                        bspId_ = bsp_->requestId();
                        *bspPending_ = bspAction();
                        motionOwned_ = true;
                    } else motionError_ = "motion_test_busy_or_unavailable";
                } else motionError_ = m.error ? m.error : "motion_not_ready";
            }
            state_ = State::Preparing;
        }
        if (!externalAudio_ && audio.id() != audioId_) {
            error_ = "audio_ownership_changed"; cancelRequested_ = true;
        } else if (!externalAudio_ && audio.failed()) {
            error_ = audio.error(); cancelRequested_ = true;
        }
        if (now - acceptedAt_ >= 30000) { error_ = "behavior_timeout"; cancelRequested_ = true; }
        if (cancelRequested_) return;
        const auto m = motion.snapshot();
        if (motionOwned_ && bspId_) {
            if (!bsp_ || bsp_->requestId() != bspId_) {
                motionOwned_ = false;
                motionError_ = error_ = "motion_ownership_changed"; cancelRequested_ = true;
                return;
            }
            const auto state = bsp_->state();
            if (state == BspMotionTest::State::Complete && !bsp_->workerActive()) motionOwned_ = false;
            else if (!bspBusy()) {
                motionError_ = error_ = bsp_->failure() ? bsp_->failure() : "motion_interrupted";
                cancelRequested_ = true;
                return;
            }
        }
        if (motionOwned_ && !bspId_ && (m.state == MotionState::Fault || m.state == MotionState::Disarmed ||
                            m.state == MotionState::Blocked)) {
            motionError_ = m.error ? m.error : "motion_interrupted";
            error_ = motionError_; cancelRequested_ = true;
            return;
        }
        if (state_ == State::Preparing) {
            if (externalAudio_ && !externalAttached_) return;
            const bool motionReady = !motionOwned_ || !bspId_ || bsp_->expressionReady(bspId_);
            const bool fallback = externalAudio_ && (!audioId_ || audio.failed());
            if (!motionReady || (!fallback && !audio.prepared())) return;
            if (!fallback) {
                audio.allowStart(audioId_);
                audio.tick(now);
                if (!audio.playing()) return;
                audioStarted_ = true;
                event(now, "audio_started");
            }
            if (bspId_) bsp_->startExpression(bspId_);
            startedAt_ = now;
            state_ = State::Active;
        }
        if (bspId_ && !motionStarted_ && bsp_->gestureSubmitted()) {
            motionStarted_ = true;
            event(bsp_->gestureStartedAt(), "motion_started");
        }
        if (audioStarted_ && !audioCompleted_ && audio.id() == audioId_ && !audio.active()) {
            audioCompleted_ = true;
            event(now, "audio_completed");
        }
        if (motionOwned_ && !bspId_ && m.state == MotionState::Ready) {
            int yaw = 0, pitch = 0;
            if (waypoint(nextPoint_, yaw, pitch)) {
                // Break Time deliberately spaces the existing small movements.
                const uint32_t spacing = behavior_ == Behavior::BreakTime ? 1600 : 350;
                if (!motionStarted_ || now - pointAt_ >= spacing) {
                    if (const char* error = motion.expressionPose(reference_, yaw, pitch, now)) {
                        motionError_ = error; error_ = error; cancelRequested_ = true;
                        return;
                    }
                    if (!motionStarted_) event(now, "motion_started");
                    motionStarted_ = true; pointAt_ = now; ++nextPoint_;
                }
            } else motionOwned_ = false;
        }
        if (!motionOwned_ && motionStarted_ && !motionCompleted_) {
            motionCompleted_ = true;
            event(bspId_ ? bsp_->finishedAt() : now, "motion_completed");
        }
        if (!motionOwned_ && !audio.resourceBusy() &&
            now - startedAt_ >= behaviorDefinition(behavior_)->minimumMs) {
            state_ = State::Completed;
            event(now, "completed");
        }
    }
    uint16_t color(uint32_t now) const {
        if (behavior_ == Behavior::Dance || behavior_ == Behavior::Celebration) {
            constexpr uint16_t colors[] = {0x07E0, 0x001F, 0xFFE0, 0xF81F};
            return colors[((now - startedAt_) / 400) % 4];
        }
        return behaviorDefinition(behavior_) ? behaviorDefinition(behavior_)->color : 0;
    }
    template<class Sensors>
    bool updateRgb(uint32_t now, Sensors& sensors, bool stopped, bool quiet,
                   bool available, bool visiblePage, bool watchTop) {
        if (rgbOwned_ && (stopped || stopped_ || quiet)) rgbSuppressed_ = true;
        if (visible() && !stopped && !quiet) {
            if (!rgbOwned_) {
                rgbOwned_ = sensors.beginTemporaryRgb(now, false, available, color(now));
                if (rgbOwned_) rgbSuppressed_ = false;
            }
            else sensors.setConversationRgb(color(now), available);
        } else if (rgbOwned_ && sensors.endListeningRgb(now, quiet, stopped || rgbSuppressed_,
                    available, visiblePage, watchTop))
            rgbOwned_ = false;
        return rgbOwned_;
    }

private:
    void event(uint32_t now, const char* phase) {
        if (!log) return;
        char line[192];
        const int n = snprintf(line, sizeof(line),
            "[%lu] EXPRESSION boot=%lu id=%lu phase=%s audio=%lu motion=%lu",
            static_cast<unsigned long>(now), static_cast<unsigned long>(boot_),
            static_cast<unsigned long>(id_), phase, static_cast<unsigned long>(audioId_),
            static_cast<unsigned long>(bspId_));
        if (n > 0 && static_cast<size_t>(n) < sizeof(line)) log->append(line, static_cast<size_t>(n));
        else log->lose();
    }
    BspMotionTest::Action bspAction() const {
        using Action = BspMotionTest::Action;
        switch (behavior_) {
            case Behavior::AngryChihuahua: return Action::GrumpyShake;
            case Behavior::Dinosaur: return Action::ShakeNo;
            case Behavior::Dance:
            case Behavior::Celebration: return Action::Dance;
            default: return Action::NodYes;
        }
    }
    bool bspBusy() const {
        return bsp_ && bsp_->requestId() == bspId_ &&
            (bsp_->workerActive() || bsp_->state() == BspMotionTest::State::Preparing ||
             bsp_->state() == BspMotionTest::State::Running);
    }
    bool waypoint(unsigned index, int& yaw, int& pitch) const {
        // Dance retains the existing BSP dance contour, scaled to reviewed steps.
        if (behavior_ == Behavior::Dance || behavior_ == Behavior::Celebration) {
            HeadTarget point;
            if (!BspMotionTest::danceWaypoint(index, point)) return false;
            yaw = point.x * 100 / 150;
            pitch = point.y;
            return true;
        }
        static constexpr int shake[][2] = {{-100, 0}, {100, 0}, {0, 0}};
        static constexpr int nod[][2] = {{0, 100}, {0, 0}, {0, 100}, {0, 0}};
        const int (*points)[2] = nod;
        unsigned count = 4;
        if (behavior_ == Behavior::AngryChihuahua || behavior_ == Behavior::Dinosaur) {
            points = shake; count = 3;
        } else if (behavior_ == Behavior::BreakTime || behavior_ == Behavior::ImportantNotification) count = 2;
        if (index >= count) return false;
        yaw = points[index][0]; pitch = points[index][1];
        if (behavior_ == Behavior::BreakTime) pitch /= 2;
        return true;
    }
    State state_ = State::Idle;
    Behavior behavior_ = Behavior::None;
    uint32_t id_ = 0, boot_ = 0, epoch_ = 0, audioId_ = 0, startedAt_ = 0, pointAt_ = 0;
    uint32_t bspId_ = 0;
    uint32_t acceptedAt_ = 0;
    BspMotionTest* bsp_ = nullptr;
    BspMotionTest::Action* bspPending_ = nullptr;
    const bool* bspReady_ = nullptr;
    unsigned nextPoint_ = 0;
    Pose reference_{};
    bool motionOwned_ = false, motionStarted_ = false, cancelRequested_ = false, stopped_ = false;
    bool externalAudio_ = false;
    bool externalAttached_ = false;
    bool audioStarted_ = false, audioCompleted_ = false, motionCompleted_ = false;
    bool rgbOwned_ = false;
    bool rgbSuppressed_ = false;
    bool stopEscalation_ = false;
    const char* cancellation_ = "not_requested";
    const char* motionSettlement_ = "not_requested";
    const char* error_ = nullptr;
    const char* motionError_ = nullptr;
};

} // namespace lab
