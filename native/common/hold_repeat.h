// hold_repeat.h — pure time-driven T6 input filters: D-pad hold repeat and the LB hold
// marker. Both take the poll timestamp as a parameter so the state machines are testable
// without Windows timers.
//
// D-pad repeat: a held D-pad direction is pulsed after a short delay (released for a few
// frames, pressed again) until the pad releases it, giving GSC a fresh press edge.
//
// LB hold marker: the initial press passes through untouched. Once LB is held past
// kHoldConfirmMs the hook emits two extra press edges per hold: gap -> pulse -> gap ->
// held again. GSC accepts the pair only at marker spacing, so rapid taps cannot look like
// a hold.
#pragma once

#include <cstdint>

namespace inputsplit::pad {

constexpr uint64_t kRepeatDelayMs = 350;
constexpr uint64_t kRepeatPressMs = 130;
constexpr uint64_t kRepeatReleaseMs = 60;

constexpr uint16_t kHoldMarkerBit = 0x0100;  // XINPUT_GAMEPAD_LEFT_SHOULDER
constexpr uint64_t kHoldConfirmMs = 650;
constexpr uint64_t kHoldGapMs = 90;
constexpr uint64_t kHoldPulseMs = 90;

struct DpadRepeatBit {
  bool held = false;
  bool releasing = false;
  uint64_t pressedAt = 0;
  uint64_t phaseAt = 0;
};

enum class HoldMarkerPhase {
  kPassThrough = 0,  // initial press passed through untouched
  kGap1,             // release gap before the first marker pulse
  kPulse1,           // first marker pulse (LB reported down)
  kGap2,             // release gap before the second marker pulse
  kRepress,          // second marker pulse; stays down until physical release
};

struct ShoulderHoldMarker {
  bool held = false;
  HoldMarkerPhase phase = HoldMarkerPhase::kPassThrough;
  uint64_t pressedAt = 0;
  uint64_t phaseAt = 0;
};

// Filters a D-pad direction on the current poll. Low four button bits are the D-pad;
// other bits pass through untouched.
inline uint16_t StepDpadRepeat(DpadRepeatBit bits[4], uint16_t buttons, uint64_t now) {
  for (int i = 0; i < 4; ++i) {
    const uint16_t bit = static_cast<uint16_t>(1u << i);
    DpadRepeatBit& st = bits[i];
    const bool down = (buttons & bit) != 0;
    if (!down) {
      st.held = false;
      st.releasing = false;
      continue;
    }
    if (!st.held) {
      st.held = true;
      st.releasing = false;
      st.pressedAt = now;
      st.phaseAt = now;
      continue;
    }
    if (now - st.pressedAt < kRepeatDelayMs) continue;
    if (st.releasing) {
      if (now - st.phaseAt >= kRepeatReleaseMs) {
        st.releasing = false;
        st.phaseAt = now;
      } else {
        buttons &= static_cast<uint16_t>(~bit);
      }
    } else if (now - st.phaseAt >= kRepeatPressMs) {
      st.releasing = true;
      st.phaseAt = now;
      buttons &= static_cast<uint16_t>(~bit);
    }
  }
  return buttons;
}

inline void ResetDpadRepeat(DpadRepeatBit bits[4]) {
  for (int i = 0; i < 4; ++i) bits[i] = DpadRepeatBit{};
}

// Filters LB on the current poll. Every phase transition is applied on the same poll that
// triggers it, so even a slow poll delivers the release -> pulse -> release -> repress
// edges instead of dropping the marker pulse. phaseAt is anchored at the transition.
inline uint16_t StepShoulderHoldMarker(ShoulderHoldMarker& sh, uint16_t buttons, uint64_t now) {
  const bool shoulderDown = (buttons & kHoldMarkerBit) != 0;
  if (!shoulderDown) {
    sh.held = false;
    sh.phase = HoldMarkerPhase::kPassThrough;
    return buttons;
  }
  if (!sh.held) {
    // First read with LB down: pass the press through unchanged.
    sh.held = true;
    sh.phase = HoldMarkerPhase::kPassThrough;
    sh.pressedAt = now;
    sh.phaseAt = now;
    return buttons;
  }
  switch (sh.phase) {
    case HoldMarkerPhase::kPassThrough:
      if (now - sh.pressedAt < kHoldConfirmMs) return buttons;
      sh.phase = HoldMarkerPhase::kGap1;
      sh.phaseAt = now;
      return static_cast<uint16_t>(buttons & ~kHoldMarkerBit);
    case HoldMarkerPhase::kGap1:
      if (now - sh.phaseAt < kHoldGapMs) {
        return static_cast<uint16_t>(buttons & ~kHoldMarkerBit);
      }
      sh.phase = HoldMarkerPhase::kPulse1;
      sh.phaseAt = now;
      return buttons;  // first marker pulse starts on this poll
    case HoldMarkerPhase::kPulse1:
      if (now - sh.phaseAt < kHoldPulseMs) return buttons;
      sh.phase = HoldMarkerPhase::kGap2;
      sh.phaseAt = now;
      return static_cast<uint16_t>(buttons & ~kHoldMarkerBit);
    case HoldMarkerPhase::kGap2:
      if (now - sh.phaseAt < kHoldGapMs) {
        return static_cast<uint16_t>(buttons & ~kHoldMarkerBit);
      }
      sh.phase = HoldMarkerPhase::kRepress;
      sh.phaseAt = now;
      return buttons;  // second marker pulse starts on this poll
    case HoldMarkerPhase::kRepress:
      // Second pulse: LB stays down until the physical release clears held.
      return buttons;
  }
  return buttons;
}

}  // namespace inputsplit::pad
