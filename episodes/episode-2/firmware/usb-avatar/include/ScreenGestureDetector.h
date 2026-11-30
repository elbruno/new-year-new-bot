// Goal: Recognize semantic gestures from M5Unified screen-touch events.
// Responsibilities: Resolve taps, double taps, long presses, and swipes without device actions.
// How it works: A timestamped reducer emits one final gesture per contact and delays single taps
// until the double-tap window closes.
#pragma once

#include <stdint.h>

namespace lab {

enum class ScreenGesture : uint8_t {
    None, Tap, DoubleTap, LongPress, SwipeUp, SwipeDown, SwipeLeft, SwipeRight, Count
};

inline const char* screenGestureName(ScreenGesture gesture) {
    switch (gesture) {
        case ScreenGesture::Tap: return "tap";
        case ScreenGesture::DoubleTap: return "double_tap";
        case ScreenGesture::LongPress: return "long_press";
        case ScreenGesture::SwipeUp: return "swipe_up";
        case ScreenGesture::SwipeDown: return "swipe_down";
        case ScreenGesture::SwipeLeft: return "swipe_left";
        case ScreenGesture::SwipeRight: return "swipe_right";
        default: return "none";
    }
}

struct ScreenTouchSample {
    int count = 0, id = 0, x = 0, y = 0;
    bool began = false, pressed = false, released = false;
    bool clicked = false, held = false, flicked = false;
    bool ordinaryFace = false;
    uint32_t pageRevision = 0, notificationRevision = 0;
};

struct ScreenGestureEvent {
    ScreenGesture gesture = ScreenGesture::None;
    uint32_t atMs = 0, durationMs = 0, startedAtMs = 0;
    int startX = 0, startY = 0, endX = 0, endY = 0;
    uint32_t pageRevision = 0, notificationRevision = 0;
    bool startedOnFace = false;
};

struct ScreenGestureBatch {
    ScreenGestureEvent events[2]{};
    uint8_t count = 0;
    bool suppressClick = false;
};

class ScreenGestureDetector {
public:
    static constexpr uint32_t kDoubleTapWindowMs = 350;
    static constexpr uint32_t kLongPressMs = 800;
    static constexpr int kTapMovementTolerance = 15;
    static constexpr int kSwipeMinimumDisplacement = 50;

    ScreenGestureBatch update(uint32_t now, const ScreenTouchSample& sample) {
        ScreenGestureBatch batch;
        if (hasPendingTap && static_cast<uint32_t>(now - pendingTapAt) > kDoubleTapWindowMs) {
            append(batch, pendingTap, now);
            hasPendingTap = false;
        }

        if (!tracking && sample.released && releaseGuard) {
            batch.suppressClick = true;
            releaseGuard = false;
            return batch;
        }
        if (sample.began && sample.count == 1) begin(now, sample);
        if (tracking && ((sample.pressed || sample.released) && sample.count != 1))
            cancelled = true;
        if (tracking && (sample.id != pointId || now - startedAt > 1500 ||
            pageRevision != sample.pageRevision || notificationRevision != sample.notificationRevision ||
            (startedOnFace && !sample.ordinaryFace)))
            cancelled = true;

        if (tracking && sample.held && !cancelled && !classified) {
            if (hasPendingTap) {
                append(batch, pendingTap, now);
                hasPendingTap = false;
            }
            append(batch, makeEvent(ScreenGesture::LongPress, now,
                static_cast<uint32_t>(now - startedAt), sample.x, sample.y), now);
            classified = true;
            suppressContactClick = true;
        } else if (tracking && sample.flicked && !cancelled && !classified) {
            const int dx = sample.x - originX;
            const int dy = sample.y - originY;
            pendingSwipe = swipe(dx, dy);
            if (pendingSwipe != ScreenGesture::None) {
                swipeEndX = sample.x;
                swipeEndY = sample.y;
                classified = true;
                suppressContactClick = true;
            } else cancelled = true;
        } else if (tracking && sample.clicked && !cancelled && !classified &&
                   within(sample.x, originX, kTapMovementTolerance) &&
                   within(sample.y, originY, kTapMovementTolerance)) {
            ScreenGestureEvent tap = makeEvent(ScreenGesture::Tap, now,
                static_cast<uint32_t>(now - startedAt), sample.x, sample.y);
            if (hasPendingTap &&
                static_cast<uint32_t>(now - pendingTapAt) <= kDoubleTapWindowMs &&
                within(tap.endX, pendingTap.endX, kTapMovementTolerance) &&
                within(tap.endY, pendingTap.endY, kTapMovementTolerance)) {
                tap.gesture = ScreenGesture::DoubleTap;
                tap.atMs = now;
                tap.durationMs = static_cast<uint32_t>(now - pendingTap.startedAtMs);
                tap.startX = pendingTap.startX;
                tap.startY = pendingTap.startY;
                tap.startedOnFace = pendingTap.startedOnFace;
                tap.pageRevision = pendingTap.pageRevision;
                tap.notificationRevision = pendingTap.notificationRevision;
                append(batch, tap, now);
                hasPendingTap = false;
                suppressContactClick = true;
            } else {
                if (hasPendingTap) {
                    append(batch, pendingTap, now);
                    hasPendingTap = false;
                }
                pendingTap = tap;
                hasPendingTap = true;
                pendingTapAt = now;
                suppressContactClick = false;
            }
            classified = true;
        } else if (tracking && sample.clicked && !classified) {
            classified = true;
            suppressContactClick = true;
        }

        if (tracking && sample.released && pendingSwipe != ScreenGesture::None && !cancelled) {
            if (hasPendingTap) {
                append(batch, pendingTap, now);
                hasPendingTap = false;
            }
            append(batch, makeEvent(pendingSwipe, now, static_cast<uint32_t>(now - startedAt),
                swipeEndX, swipeEndY), now);
        }
        if (tracking && sample.released && (cancelled || suppressContactClick)) {
            batch.suppressClick = true;
            releaseGuard = true;
        }
        if (tracking && sample.released) clearContact();
        if (!sample.pressed && !sample.released && !sample.began) {
            tracking = false;
            cancelled = false;
            classified = false;
            suppressContactClick = false;
            pendingSwipe = ScreenGesture::None;
            releaseGuard = false;
        }
        return batch;
    }

    void reset() {
        hasPendingTap = false;
        clearContact();
        pendingSwipe = ScreenGesture::None;
        suppressContactClick = false;
        releaseGuard = false;
    }

private:
    bool hasPendingTap = false, tracking = false, cancelled = false, classified = false;
    bool suppressContactClick = false;
    bool releaseGuard = false;
    ScreenGesture pendingSwipe = ScreenGesture::None;
    uint32_t pendingTapAt = 0, startedAt = 0;
    int originX = 0, originY = 0, pointId = 0;
    int swipeEndX = 0, swipeEndY = 0;
    ScreenGestureEvent pendingTap{};
    bool startedOnFace = false;
    uint32_t pageRevision = 0, notificationRevision = 0;

    static bool within(int value, int origin, int tolerance) {
        const int difference = value - origin;
        return difference >= -tolerance && difference <= tolerance;
    }

    static ScreenGesture swipe(int dx, int dy) {
        const int absX = dx < 0 ? -dx : dx;
        const int absY = dy < 0 ? -dy : dy;
        if (absX < kSwipeMinimumDisplacement && absY < kSwipeMinimumDisplacement)
            return ScreenGesture::None;
        if (absX > absY) return dx < 0 ? ScreenGesture::SwipeLeft : ScreenGesture::SwipeRight;
        return dy < 0 ? ScreenGesture::SwipeUp : ScreenGesture::SwipeDown;
    }

    void begin(uint32_t now, const ScreenTouchSample& sample) {
        tracking = true;
        cancelled = false;
        classified = false;
        pendingSwipe = ScreenGesture::None;
        releaseGuard = false;
        pointId = sample.id;
        originX = sample.x;
        originY = sample.y;
        startedAt = now;
        startedOnFace = sample.ordinaryFace;
        pageRevision = sample.pageRevision;
        notificationRevision = sample.notificationRevision;
    }

    ScreenGestureEvent makeEvent(ScreenGesture gesture, uint32_t now, uint32_t duration,
                                 int x, int y) const {
        return {gesture, now, duration, startedAt, originX, originY, x, y,
            pageRevision, notificationRevision, startedOnFace};
    }

    static void append(ScreenGestureBatch& batch, const ScreenGestureEvent& event, uint32_t now) {
        if (batch.count < sizeof(batch.events) / sizeof(batch.events[0])) {
            batch.events[batch.count] = event;
            batch.events[batch.count].atMs = now;
            ++batch.count;
        }
    }

    void clearContact() {
        tracking = false;
        cancelled = false;
        classified = false;
        pendingSwipe = ScreenGesture::None;
    }
};

} // namespace lab
