// Goal: Render the Wi-Fi firmware status strip while minimizing display writes.
// Responsibilities: Cache icon state, poll battery status, and draw the firmware version.
// How it works: Compare each icon key before rendering it into a fixed pixel buffer.
#if defined(NETBOT_WIFI_LAB) && !defined(NETBOT_LESSON_EXAMPLES)
#include "WifiStatusBar.h"
#include <M5Unified.h>
#include "LabDevice.h"
#include "LabPlatform.h"

namespace lab::ui {
namespace {
class StatusBarRenderer {
public:
    void invalidate() {
        for (int& key : drawnStrip_) key = status_icons::kUnset;
        drawnVersion_ = false;
    }

    void drawFirmwareVersion() {
        if (drawnVersion_) return;
        const auto style = M5.Display.getTextStyle();
        const auto* font = M5.Display.getFont();
        M5.Display.setFont(&fonts::Font0);
        M5.Display.setTextSize(2.0f);
        M5.Display.setTextDatum(textdatum_t::middle_right);
        M5.Display.setTextColor(0xFFFF, 0);
        M5.Display.drawString(kFirmwareVersionLabel, status_icons::kVersionRight, status_icons::kVersionY);
        M5.Display.setFont(font);
        M5.Display.setTextStyle(style);
        drawnVersion_ = true;
    }

    void updateBattery(uint32_t now) {
        if (batteryRead_ && now - lastBatteryRead_ < kBatteryPollMs) return;
        const int32_t level = M5.Power.getBatteryLevel();
        batteryLevel_ = level >= 0 && level <= 100 ? level : -1;
        batteryCharging_ = batteryLevel_ >= 0 && static_cast<int>(M5.Power.isCharging()) == 1;
        lastBatteryRead_ = now;
        batteryRead_ = true;
    }

    void draw(uint32_t now, bool visible, bool quiet, const Platform& platform, const Device& device) {
        if (!visible) {
            invalidate();
            return;
        }

        const auto& network = platform.network;
        const status_icons::Wifi wifi = status_icons::wifiIcon(network.state, network.ap, network.error);
        drawIcon(0, status_icons::key(wifi, now), [wifi, now](uint16_t* pixels) {
            status_icons::render(wifi, status_icons::phase(now), pixels);
        });
        drawIcon(1, status_icons::quietKey(quiet), [quiet](uint16_t* pixels) {
            status_icons::renderQuiet(quiet, pixels);
        });
        drawIcon(2, status_icons::batteryKey(batteryLevel_, batteryCharging_),
            [this](uint16_t* pixels) { status_icons::renderBattery(batteryLevel_, batteryCharging_, pixels); });

        const bool companionPresent = platform.companionPresent(now);
        const bool microphoneRecording = device.microphoneCapture &&
            device.microphoneCapture->recordingIndicator();
        drawIcon(3, status_icons::microphoneStatusKey(microphoneRecording, companionPresent),
            [microphoneRecording, companionPresent](uint16_t* pixels) {
                if (microphoneRecording) status_icons::renderMicrophone(true, pixels);
                else status_icons::renderCompanion(companionPresent, pixels);
            });
        drawFirmwareVersion();
    }

#if defined(NETBOT_TEST_BUILD)
    StatusBarTestSnapshot snapshot() const {
        StatusBarTestSnapshot result;
        for (int slot = 0; slot < status_icons::kSlotCount; ++slot) result.drawnStrip[slot] = drawnStrip_[slot];
        result.lastBatteryRead = lastBatteryRead_;
        result.batteryLevel = batteryLevel_;
        result.batteryCharging = batteryCharging_;
        result.batteryRead = batteryRead_;
        result.drawnVersion = drawnVersion_;
        return result;
    }
#endif

private:
    template <typename Renderer>
    void drawIcon(int slot, int key, Renderer render) {
        if (key == drawnStrip_[slot]) return;
        render(statusPixels_);
        M5.Display.pushImage(status_icons::slotX(slot), status_icons::kStripY,
                             status_icons::kSize, status_icons::kSize, statusPixels_);
        drawnStrip_[slot] = key;
    }

    int drawnStrip_[status_icons::kSlotCount] = {
        status_icons::kUnset, status_icons::kUnset, status_icons::kUnset, status_icons::kUnset};
    uint16_t statusPixels_[status_icons::kPixels]{};
    uint32_t lastBatteryRead_ = 0;
    int32_t batteryLevel_ = -1;
    bool batteryCharging_ = false;
    bool batteryRead_ = false;
    bool drawnVersion_ = false;
};

StatusBarRenderer statusBarRenderer;
}

void invalidateStatusStrip() { statusBarRenderer.invalidate(); }
void drawFirmwareVersion() { statusBarRenderer.drawFirmwareVersion(); }
void updateBattery(uint32_t now) { statusBarRenderer.updateBattery(now); }
void drawStatusStrip(uint32_t now, bool visible, bool quiet, const Platform& platform, const Device& device) {
    statusBarRenderer.draw(now, visible, quiet, platform, device);
}

#if defined(NETBOT_TEST_BUILD)
StatusBarTestSnapshot statusBarTestSnapshot() { return statusBarRenderer.snapshot(); }
#endif
}
#endif
