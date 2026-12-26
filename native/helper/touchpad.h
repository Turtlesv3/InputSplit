// touchpad.h — touchpad state and HID contact decoding for PlayStation controllers.
#pragma once

#include <cstddef>
#include <cstdint>

namespace inputsplit::helper {

constexpr uint16_t kDs4TouchWidth = 1920;
constexpr uint16_t kDs4TouchHeight = 943;
constexpr uint16_t kDs5TouchWidth = 1920;
constexpr uint16_t kDs5TouchHeight = 1070;
constexpr uint16_t kVirtualTouchWidth = 1920;
constexpr uint16_t kVirtualTouchHeight = 1080;

struct TouchContact {
  bool active = false;
  uint8_t id = 0;
  uint16_t x = 0;
  uint16_t y = 0;

  bool operator==(const TouchContact& other) const {
    return active == other.active && id == other.id && x == other.x && y == other.y;
  }
  bool operator!=(const TouchContact& other) const { return !(*this == other); }
};

struct TouchpadState {
  bool supported = false;
  bool click = false;
  uint16_t width = 0;
  uint16_t height = 0;
  TouchContact contacts[2];

  bool operator==(const TouchpadState& other) const {
    return supported == other.supported && click == other.click && width == other.width &&
           height == other.height && contacts[0] == other.contacts[0] &&
           contacts[1] == other.contacts[1];
  }
  bool operator!=(const TouchpadState& other) const { return !(*this == other); }
};

// One contact: a counter byte (bit 7 clear = down, bits 0..6 = tracking id) and three
// packed bytes holding 12-bit X and Y.
inline void DecodeTouchContact(uint8_t counter, const uint8_t data[3], TouchContact& out) {
  out.active = (counter & 0x80) == 0;
  out.id = static_cast<uint8_t>(counter & 0x7f);
  out.x = static_cast<uint16_t>(data[0] | ((data[1] & 0x0f) << 8));
  out.y = static_cast<uint16_t>((data[1] >> 4) | (data[2] << 4));
}

// DualShock 4 and DualSense reports hold two contacts back to back:
// counter1, data1[3], counter2, data2[3]. Returns false when the report is too short.
inline bool ParseTouchContacts(const uint8_t* report, size_t size, size_t index,
                               TouchpadState& out) {
  if (report == nullptr || index + 8 > size) return false;
  DecodeTouchContact(report[index], report + index + 1, out.contacts[0]);
  DecodeTouchContact(report[index + 4], report + index + 5, out.contacts[1]);
  return true;
}

// DualShock 4 input reports (offsets cross-checked against SDL_hidapi_ps4.c):
//   0x01 USB:    PS/touchpad-click at 7, contacts at 35 (packet starts at byte 1)
//   0x11 BT:     PS/touchpad-click at 9, contacts at 37 (packet starts at byte 3)
// A short non-enhanced report still has the buttons but no contact data.
inline bool ParseDs4Touchpad(const uint8_t* r, size_t n, TouchpadState& out) {
  out = TouchpadState{};
  if (r == nullptr || n < 10) return false;
  if (r[0] == 0x01) {
    out.supported = true;
    out.width = kDs4TouchWidth;
    out.height = kDs4TouchHeight;
    out.click = (r[7] & 0x02) != 0;
    ParseTouchContacts(r, n, 35, out);
    return true;
  }
  if (r[0] == 0x11 && n >= 12) {
    out.supported = true;
    out.width = kDs4TouchWidth;
    out.height = kDs4TouchHeight;
    out.click = (r[9] & 0x02) != 0;
    ParseTouchContacts(r, n, 37, out);
    return true;
  }
  return false;
}

// DualSense input reports (offsets cross-checked against SDL_hidapi_ps5.c):
//   0x01 USB full:   click at 10, contacts at 33
//   0x01 alt/short:  simple 10/78-byte reports have no contacts (click at 7); shorter
//                    alternate packets put contacts at 32
//   0x31 BT full:    click at 11, contacts at 34 (n > 54)
//   0x31 BT alt:     click at 11, contacts at 33 (n <= 54)
// The full/alternate split mirrors BatteryFromReport's report-length heuristic.
inline bool ParseDs5Touchpad(const uint8_t* r, size_t n, TouchpadState& out) {
  out = TouchpadState{};
  if (r == nullptr || n < 10) return false;
  if (r[0] == 0x01) {
    out.supported = true;
    out.width = kDs5TouchWidth;
    out.height = kDs5TouchHeight;
    if (n == 10 || n == 78) {
      out.click = (r[7] & 0x02) != 0;
      return true;
    }
    out.click = (r[10] & 0x02) != 0;
    if (n > 53) {
      ParseTouchContacts(r, n, 33, out);
    } else {
      ParseTouchContacts(r, n, 32, out);
    }
    return true;
  }
  if (r[0] == 0x31 && n >= 12) {
    out.supported = true;
    out.width = kDs5TouchWidth;
    out.height = kDs5TouchHeight;
    out.click = (r[11] & 0x02) != 0;
    if (n > 54) {
      ParseTouchContacts(r, n, 34, out);
    } else {
      ParseTouchContacts(r, n, 33, out);
    }
    return true;
  }
  return false;
}

}  // namespace inputsplit::helper
