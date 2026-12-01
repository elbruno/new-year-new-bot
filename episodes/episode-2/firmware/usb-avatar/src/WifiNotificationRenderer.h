// Goal: Render notification cards independently from firmware page orchestration.
// Responsibilities: Draw notification identity, title, preview, and detail content.
// How it works: Render the immutable notification snapshot supplied by the caller.
#pragma once

#include <cstdint>
#include "LabNotification.h"

namespace lab::ui {
void drawNotification(const lab::NotificationSnapshot& notification, bool detail,
                      const uint16_t* neutralAvatar);
}
