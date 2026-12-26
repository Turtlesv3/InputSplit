// xinput_merge.h — pure XInput gamepad merge rules shared by the hook and its tests.
//
// The slot lock merges every connected controller into the game's player 1: buttons OR
// together, triggers take the stronger value, and each stick follows whichever pad
// deflects it further. The chosen slot is merged first so it wins exact ties.
#pragma once

#include <cstdint>

namespace inputsplit::pad {

template <typename Pad>
inline int64_t StickMagnitude(int16_t x, int16_t y) {
  return static_cast<int64_t>(x) * x + static_cast<int64_t>(y) * y;
}

template <typename Pad>
inline void MergeGamepad(const Pad& source, Pad& merged) {
  merged.wButtons = static_cast<uint16_t>(merged.wButtons | source.wButtons);
  if (source.bLeftTrigger > merged.bLeftTrigger) merged.bLeftTrigger = source.bLeftTrigger;
  if (source.bRightTrigger > merged.bRightTrigger) merged.bRightTrigger = source.bRightTrigger;
  if (StickMagnitude<Pad>(source.sThumbLX, source.sThumbLY) >
      StickMagnitude<Pad>(merged.sThumbLX, merged.sThumbLY)) {
    merged.sThumbLX = source.sThumbLX;
    merged.sThumbLY = source.sThumbLY;
  }
  if (StickMagnitude<Pad>(source.sThumbRX, source.sThumbRY) >
      StickMagnitude<Pad>(merged.sThumbRX, merged.sThumbRY)) {
    merged.sThumbRX = source.sThumbRX;
    merged.sThumbRY = source.sThumbRY;
  }
}

template <typename Pad>
inline bool SameGamepad(const Pad& a, const Pad& b) {
  return a.wButtons == b.wButtons && a.bLeftTrigger == b.bLeftTrigger &&
         a.bRightTrigger == b.bRightTrigger && a.sThumbLX == b.sThumbLX &&
         a.sThumbLY == b.sThumbLY && a.sThumbRX == b.sThumbRX && a.sThumbRY == b.sThumbRY;
}

}  // namespace inputsplit::pad
