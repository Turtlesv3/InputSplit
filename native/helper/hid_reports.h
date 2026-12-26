// hid_reports.h — pure HID input-report decoding for PlayStation and Switch controllers.
//
// Kept free of Windows headers so host tests can exercise every report layout, battery
// byte and invalid/short report path directly.
#pragma once

#include <algorithm>
#include <cstddef>
#include <cstdint>

#include "touchpad.h"

namespace inputsplit::helper {

constexpr uint16_t kSonyVendor = 0x054c;
constexpr uint16_t kNintendoVendor = 0x057e;

// XInput gamepad button bits (same values as XINPUT_GAMEPAD_*).
constexpr uint16_t kPadDpadUp = 0x0001;
constexpr uint16_t kPadDpadDown = 0x0002;
constexpr uint16_t kPadDpadLeft = 0x0004;
constexpr uint16_t kPadDpadRight = 0x0008;
constexpr uint16_t kPadStart = 0x0010;
constexpr uint16_t kPadBack = 0x0020;
constexpr uint16_t kPadLeftThumb = 0x0040;
constexpr uint16_t kPadRightThumb = 0x0080;
constexpr uint16_t kPadLeftShoulder = 0x0100;
constexpr uint16_t kPadRightShoulder = 0x0200;
constexpr uint16_t kPadGuide = 0x0400;
constexpr uint16_t kPadA = 0x1000;
constexpr uint16_t kPadB = 0x2000;
constexpr uint16_t kPadX = 0x4000;
constexpr uint16_t kPadY = 0x8000;

enum class Kind { DualShock3, DualShock4, DualSense, SwitchPro };

inline bool KindOf(uint16_t vendor, uint16_t product, Kind& kind) {
  if (vendor == kSonyVendor) {
    if (product == 0x0268) {
      kind = Kind::DualShock3;
      return true;
    }
    if (product == 0x05c4 || product == 0x09cc || product == 0x0ba0) {
      kind = Kind::DualShock4;
      return true;
    }
    if (product == 0x0ce6 || product == 0x0df2) {
      kind = Kind::DualSense;
      return true;
    }
  }
  if (vendor == kNintendoVendor && product == 0x2009) {
    kind = Kind::SwitchPro;
    return true;
  }
  return false;
}

inline const char* KindName(Kind kind) {
  switch (kind) {
    case Kind::DualShock3: return "DualShock 3";
    case Kind::DualShock4: return "DualShock 4";
    case Kind::DualSense: return "DualSense";
    case Kind::SwitchPro: return "Switch Pro Controller";
  }
  return "controller";
}

struct PadReportState {
  uint16_t buttons = 0;
  uint8_t leftTrigger = 0;
  uint8_t rightTrigger = 0;
  int16_t thumbLX = 0;
  int16_t thumbLY = 0;
  int16_t thumbRX = 0;
  int16_t thumbRY = 0;
};

// HID axis 0..255 (128 = centre) to an XInput thumb value. HID Y grows downwards.
inline int16_t AxisX(uint8_t v) { return static_cast<int16_t>(static_cast<int>(v) * 257 - 32768); }
inline int16_t AxisY(uint8_t v) { return static_cast<int16_t>(32767 - static_cast<int>(v) * 257); }

inline uint16_t Hat(uint8_t hat) {
  static const uint16_t kHat[8] = {
      kPadDpadUp,
      kPadDpadUp | kPadDpadRight,
      kPadDpadRight,
      kPadDpadDown | kPadDpadRight,
      kPadDpadDown,
      kPadDpadDown | kPadDpadLeft,
      kPadDpadLeft,
      kPadDpadUp | kPadDpadLeft,
  };
  return hat < 8 ? kHat[hat] : 0;
}

// DualShock 4 layout (also DualSense's short Bluetooth report): sticks at b..b+3, hat and
// face buttons at b+4, shoulders at b+5, PS at b+6, triggers at b+7 and b+8.
inline void ParsePlayStation(const uint8_t* r, int b, int face, int shoulders, int ps, int l2,
                             int r2, PadReportState& pad) {
  pad.thumbLX = AxisX(r[b]);
  pad.thumbLY = AxisY(r[b + 1]);
  pad.thumbRX = AxisX(r[b + 2]);
  pad.thumbRY = AxisY(r[b + 3]);
  const uint8_t f = r[face];
  uint16_t buttons = Hat(static_cast<uint8_t>(f & 0x0F));
  if (f & 0x10) buttons |= kPadX;  // square
  if (f & 0x20) buttons |= kPadA;  // cross
  if (f & 0x40) buttons |= kPadB;  // circle
  if (f & 0x80) buttons |= kPadY;  // triangle
  const uint8_t s = r[shoulders];
  if (s & 0x01) buttons |= kPadLeftShoulder;
  if (s & 0x02) buttons |= kPadRightShoulder;
  if (s & 0x10) buttons |= kPadBack;   // share / create
  if (s & 0x20) buttons |= kPadStart;  // options
  if (s & 0x40) buttons |= kPadLeftThumb;
  if (s & 0x80) buttons |= kPadRightThumb;
  if (r[ps] & 0x01) buttons |= kPadGuide;
  pad.buttons = buttons;
  pad.leftTrigger = r[l2];
  pad.rightTrigger = r[r2];
}

inline int16_t Stick12(int v, bool invert) {
  int value = (v - 2048) * 16;
  if (invert) value = -value;
  return static_cast<int16_t>(std::clamp(value, -32768, 32767));
}

// Switch Pro: the full report 0x30 (after a driver such as Steam switched it on) or the
// simple HID report 0x3F (default over Bluetooth). Buttons follow their position, so the
// bottom button (B on a Switch controller) is A, like on an Xbox controller.
inline bool ParseSwitch(const uint8_t* r, size_t n, PadReportState& pad) {
  if (r == nullptr || n < 1) return false;
  uint16_t buttons = 0;
  if (r[0] == 0x30 && n >= 12) {
    const uint8_t right = r[3], mid = r[4], left = r[5];
    if (right & 0x01) buttons |= kPadX;  // Y
    if (right & 0x02) buttons |= kPadY;  // X
    if (right & 0x04) buttons |= kPadA;  // B
    if (right & 0x08) buttons |= kPadB;  // A
    if (right & 0x40) buttons |= kPadRightShoulder;
    if (mid & 0x01) buttons |= kPadBack;
    if (mid & 0x02) buttons |= kPadStart;
    if (mid & 0x04) buttons |= kPadRightThumb;
    if (mid & 0x08) buttons |= kPadLeftThumb;
    if (mid & 0x10) buttons |= kPadGuide;
    if (left & 0x01) buttons |= kPadDpadDown;
    if (left & 0x02) buttons |= kPadDpadUp;
    if (left & 0x04) buttons |= kPadDpadRight;
    if (left & 0x08) buttons |= kPadDpadLeft;
    if (left & 0x40) buttons |= kPadLeftShoulder;
    pad.rightTrigger = (right & 0x80) ? 255 : 0;  // ZR
    pad.leftTrigger = (left & 0x80) ? 255 : 0;    // ZL
    // HID Y grows downwards (0 = up); XInput Y grows upwards: invert both vertical sticks.
    pad.thumbLX = Stick12(r[6] | ((r[7] & 0x0F) << 8), false);
    pad.thumbLY = Stick12((r[7] >> 4) | (r[8] << 4), true);
    pad.thumbRX = Stick12(r[9] | ((r[10] & 0x0F) << 8), false);
    pad.thumbRY = Stick12((r[10] >> 4) | (r[11] << 4), true);
  } else if (r[0] == 0x3F && n >= 12) {
    const uint8_t a = r[1], b = r[2];
    if (a & 0x01) buttons |= kPadA;  // B
    if (a & 0x02) buttons |= kPadB;  // A
    if (a & 0x04) buttons |= kPadX;  // Y
    if (a & 0x08) buttons |= kPadY;  // X
    if (a & 0x10) buttons |= kPadLeftShoulder;
    if (a & 0x20) buttons |= kPadRightShoulder;
    pad.leftTrigger = (a & 0x40) ? 255 : 0;
    pad.rightTrigger = (a & 0x80) ? 255 : 0;
    if (b & 0x01) buttons |= kPadBack;
    if (b & 0x02) buttons |= kPadStart;
    if (b & 0x04) buttons |= kPadLeftThumb;
    if (b & 0x08) buttons |= kPadRightThumb;
    if (b & 0x10) buttons |= kPadGuide;
    buttons |= Hat(r[3]);
    auto u16 = [&](int i) { return static_cast<int>(r[i] | (r[i + 1] << 8)); };
    pad.thumbLX = static_cast<int16_t>(u16(4) - 32768);
    pad.thumbLY = static_cast<int16_t>(32767 - u16(6));
    pad.thumbRX = static_cast<int16_t>(u16(8) - 32768);
    pad.thumbRY = static_cast<int16_t>(32767 - u16(10));
  } else {
    return false;
  }
  pad.buttons = buttons;
  return true;
}

inline bool ParseReport(Kind kind, const uint8_t* r, size_t n, PadReportState& pad,
                        TouchpadState& touchpad) {
  if (r == nullptr || n < 10) return false;
  switch (kind) {
    case Kind::DualShock3: {
      // Report 0x01: sticks 6..9, buttons 2/3, PS at 4, triggers 18/19.
      if (r[0] != 0x01 || r[1] == 0xff) return false;
      pad.thumbLX = AxisX(r[6]);
      pad.thumbLY = AxisY(r[7]);
      pad.thumbRX = AxisX(r[8]);
      pad.thumbRY = AxisY(r[9]);
      uint16_t buttons = 0;
      const uint8_t b2 = r[2];
      if (b2 & 0x01) buttons |= kPadBack;
      if (b2 & 0x02) buttons |= kPadLeftThumb;
      if (b2 & 0x04) buttons |= kPadRightThumb;
      if (b2 & 0x08) buttons |= kPadStart;
      if (b2 & 0x10) buttons |= kPadDpadUp;
      if (b2 & 0x20) buttons |= kPadDpadRight;
      if (b2 & 0x40) buttons |= kPadDpadDown;
      if (b2 & 0x80) buttons |= kPadDpadLeft;
      const uint8_t b3 = r[3];
      if (b3 & 0x02) buttons |= kPadLeftShoulder;
      if (b3 & 0x04) buttons |= kPadRightShoulder;
      if (b3 & 0x10) buttons |= kPadY;  // triangle
      if (b3 & 0x20) buttons |= kPadB;  // circle
      if (b3 & 0x40) buttons |= kPadA;  // cross
      if (b3 & 0x80) buttons |= kPadX;  // square
      if (r[4] & 0x01) buttons |= kPadGuide;
      if (n >= 20) {
        pad.leftTrigger = r[18];
        pad.rightTrigger = r[19];
      }
      pad.buttons = buttons;
      return true;
    }
    case Kind::DualShock4: {
      if (r[0] == 0x01) {
        ParsePlayStation(r, 1, 5, 6, 7, 8, 9, pad);
        ParseDs4Touchpad(r, n, touchpad);
        return true;
      }
      if (r[0] == 0x11 && n >= 12) {
        ParsePlayStation(r, 3, 7, 8, 9, 10, 11, pad);
        ParseDs4Touchpad(r, n, touchpad);
        return true;
      }
      return false;
    }
    case Kind::DualSense: {
      if (r[0] == 0x01) {
        // 10-byte and 78-byte 0x01 reports use the simple layout; USB full reports
        // (64 bytes) carry sticks/triggers at 1..6 and buttons at 8/9/10.
        if (n == 10 || n == 78) {
          ParsePlayStation(r, 1, 5, 6, 7, 8, 9, pad);
        } else {
          ParsePlayStation(r, 1, 8, 9, 10, 5, 6, pad);
        }
        ParseDs5Touchpad(r, n, touchpad);
        return true;
      }
      if (r[0] == 0x31 && n >= 12) {
        ParsePlayStation(r, 2, 9, 10, 11, 6, 7, pad);
        ParseDs5Touchpad(r, n, touchpad);
        return true;
      }
      return false;
    }
    case Kind::SwitchPro:
      return ParseSwitch(r, n, pad);
  }
  return false;
}

inline bool ParseDs4Battery(uint8_t raw, int& percent) {
  const uint8_t level = raw & 0x0f;
  const bool charging = (raw & 0x10) != 0;
  if (charging && level > 11) return false;
  percent = std::min<int>(level * 10 + 5, 100);
  return true;
}

inline bool ParseDs5BatteryByte(uint8_t raw, int& percent) {
  const uint8_t status = (raw >> 4) & 0x0f;
  const uint8_t level = raw & 0x0f;
  if (level == 0x0c) return false;  // controller isn't reporting battery levels
  if (status == 0 || status == 1) {
    percent = std::min<int>(level * 10 + 5, 100);
  } else if (status == 2) {
    percent = 100;
  } else {
    return false;
  }
  return true;
}

// Reads the battery byte from an input report. DualShock 4 USB reports carry it at raw
// index 30 (Bluetooth 0x11 at 32); DualSense USB at 53 (Bluetooth 0x31 at 54) in the full
// state packet, or 30/31 in the alternate (dongle/third-party) packet. The layout is chosen
// by report length, since the alternate packet is shorter than the full packet's byte.
inline bool BatteryFromReport(Kind kind, const uint8_t* r, size_t n, int& percent) {
  if (r == nullptr || n == 0) return false;
  switch (kind) {
    case Kind::DualShock3:
    case Kind::SwitchPro:
      return false;
    case Kind::DualShock4:
      if (r[0] == 0x01 && n > 30) return ParseDs4Battery(r[30], percent);
      if (r[0] == 0x11 && n > 32) return ParseDs4Battery(r[32], percent);
      return false;
    case Kind::DualSense:
      if (r[0] == 0x31) {
        if (n > 54) return ParseDs5BatteryByte(r[54], percent);
        if (n > 31) return ParseDs5BatteryByte(r[31], percent);
        return false;
      }
      if (r[0] == 0x01 && n != 10 && n != 78) {
        if (n > 53) return ParseDs5BatteryByte(r[53], percent);
        if (n > 30) return ParseDs5BatteryByte(r[30], percent);
      }
      return false;
  }
  return false;
}

}  // namespace inputsplit::helper
