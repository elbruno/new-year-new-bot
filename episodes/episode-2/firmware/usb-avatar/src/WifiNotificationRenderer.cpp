// Goal: Render notification cards for the Wi-Fi firmware display.
// Responsibilities: Draw the notification artwork and bounded text without changing notification state.
// How it works: Select the presentation from the immutable snapshot and restore the prior text style.
#if defined(NETBOT_WIFI_LAB) && !defined(NETBOT_LESSON_EXAMPLES)
#include "WifiNotificationRenderer.h"
#include <cstring>
#include <M5Unified.h>
#include <M5StackChan.h>

namespace lab::ui {
namespace {
void drawEmailAvatar(const uint16_t* neutralAvatar) {
    uint16_t row[40];
    for (int y = 0; y < 30; ++y) {
        for (int x = 0; x < 40; ++x) row[x] = neutralAvatar[(y * 8) * 320 + x * 8];
        M5.Display.pushImage(8, 4 + y, 40, 1, row);
    }
}
}

void drawNotification(const lab::NotificationSnapshot& notification, bool detail,
                      const uint16_t* neutralAvatar) {
    const auto style = M5.Display.getTextStyle();
    const auto* font = M5.Display.getFont();
    constexpr uint16_t background = 0x1083;
    const bool email = !strcmp(notification.templateId, "demo_important_email");
    const bool build = !strcmp(notification.templateId, "demo_github_action_failed");
    const uint16_t accent = build ? 0xFD20 : 0x07FF;
    const char* heading = email ? "Email | Simulation" :
        build ? "GitHub build | Simulation" : "NET Bot | Simulation";
    if (email) {
        drawEmailAvatar(neutralAvatar);
        M5.Display.fillRect(58, 8, 24, 16, accent);
        M5.Display.fillRect(60, 10, 20, 12, background);
        for (int step = 0; step < 10; ++step) {
            M5.Display.fillRect(60 + step, 10 + step / 2, 1, 2, accent);
            M5.Display.fillRect(79 - step, 10 + step / 2, 1, 2, accent);
        }
    } else if (build) {
        M5.Display.fillRect(10, 11, 28, 3, accent);
        for (int x : {10, 21, 32}) M5.Display.fillRect(x, 6, 6, 13, accent);
        M5.Display.fillRect(21, 4, 6, 17, background);
        for (int step = 0; step < 8; ++step) {
            M5.Display.fillRect(20 + step, 8 + step, 1, 2, accent);
            M5.Display.fillRect(27 - step, 8 + step, 1, 2, accent);
        }
    }
    M5.Display.setFont(&fonts::Font2);
    M5.Display.setTextSize(1.0f);
    M5.Display.setTextDatum(textdatum_t::middle_center);
    M5.Display.setTextColor(accent, background);
    M5.Display.drawString(heading, email ? 194 : build ? 180 : 160, 14);
    M5.Display.setFont(&fonts::Font0);
    M5.Display.setTextSize(2.0f);
    const int titleWidth = M5.Display.textWidth(notification.title);
    if (titleWidth > 304) M5.Display.setTextSize(2.0f * 304 / titleWidth);
    M5.Display.setTextColor(0xFFFF, background);
    M5.Display.drawString(notification.title, 160, email ? 42 : 34);
    M5.Display.setFont(&fonts::Font2);
    M5.Display.setTextSize(1.0f);
    const char* text = detail ? notification.detail : "Open to review this demo item";
    for (int line = 0; *text && line < 2; ++line) {
        char buffer[241]{};
        size_t length = 0, lastSpace = 0;
        while (text[length] && length < sizeof(buffer) - 1) {
            buffer[length] = text[length];
            if (M5.Display.textWidth(buffer) > 304) {
                buffer[length] = '\0';
                break;
            }
            if (text[length] == ' ') lastSpace = length;
            ++length;
        }
        if (text[length] && lastSpace) length = lastSpace;
        buffer[length] = '\0';
        M5.Display.drawString(buffer, 160, (email ? 63 : 50) + line * 16);
        text += length;
        while (*text == ' ') ++text;
    }
    M5.Display.setFont(font);
    M5.Display.setTextStyle(style);
}
}
#endif
