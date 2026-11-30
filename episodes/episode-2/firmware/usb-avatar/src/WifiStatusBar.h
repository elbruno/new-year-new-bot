// Goal: Keep the Wi-Fi firmware status strip rendering independent from page orchestration.
// Responsibilities: Own status-strip drawing, cached icon state, firmware version label, and battery polling.
// How it works: Draw only changed icons and retain fixed-size pixel storage between frames.
#pragma once

#include <cstdint>
#include "StatusIcons.h"

#ifndef NETBOT_FIRMWARE_VERSION
#error "Build with release_metadata.py or PlatformIO to select a catalog version."
#endif

namespace lab {
class Device;
class Platform;

namespace ui {
inline constexpr uint32_t kBatteryPollMs = 30000;
inline constexpr char kFirmwareVersionLabel[] = "v" NETBOT_FIRMWARE_VERSION;
static_assert((sizeof(kFirmwareVersionLabel) - 1) * status_icons::kVersionGlyphWidth <=
              status_icons::kVersionRight - status_icons::kVersionLeft, "Firmware version is too wide.");

void invalidateStatusStrip();
void drawFirmwareVersion();
void updateBattery(uint32_t now);
void drawStatusStrip(uint32_t now, bool visible, bool quiet, const Platform& platform, const Device& device);

#if defined(NETBOT_TEST_BUILD)
struct StatusBarTestSnapshot {
    int drawnStrip[status_icons::kSlotCount]{};
    uint32_t lastBatteryRead = 0;
    int32_t batteryLevel = -1;
    bool batteryCharging = false;
    bool batteryRead = false;
    bool drawnVersion = false;
};

StatusBarTestSnapshot statusBarTestSnapshot();
#endif
}
}
