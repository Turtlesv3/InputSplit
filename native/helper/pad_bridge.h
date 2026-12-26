// pad_bridge.h — PlayStation and Nintendo controllers as XInput controllers for isolated
// games (no driver, no virtual device: only games with InputSplit's hook see them), plus
// virtual pads fed by an agent through the helper API.
//
// While enabled, the bridge opens every DualShock 3/4, DualSense and Switch Pro controller
// it finds, gives each one an XInput slot that no real Xbox controller uses, and keeps that
// slot's state in the shared memory section the hook reads (hook_protocol.h). The hook
// answers XInputGetState from it and writes vibration requests back. Virtual pads reserve
// slots the same way and are fed through createVirtualPad/updateVirtualPad.
#pragma once

#include <windows.h>
#include <xinput.h>

#include <cstdint>
#include <string>

#include "rpc.h"
#include "touchpad.h"

namespace inputsplit::helper {

// Who is calling a virtual-pad method (the stdio API is the trusted app; the control pipe
// authenticates pads against the client process).
struct PadCaller {
  bool fromControlPipe = false;
  uint32_t callerPid = 0;
};

// Metadata of whatever the bridge holds in a slot (physical bridged controller or virtual
// pad). Used by the controller list to show bridged pads in their XInput slot.
struct PadSlotDescription {
  bool present = false;
  bool connected = false;
  bool virtualPad = false;
  bool wireless = false;
  uint16_t vendorId = 0;
  uint16_t productId = 0;
  uint8_t batteryType = 0xFF;   // BATTERY_TYPE_* or 0xFF when unknown
  uint8_t batteryLevel = 0;     // BATTERY_LEVEL_*
  bool touchpad = false;        // DualShock 4 / DualSense / virtual pads
  uint32_t ownerPid = 0;        // virtual pads only
  std::string name;             // virtual pads only
};

class PadBridge {
 public:
  static PadBridge& Instance();

  void SetEnabled(bool enabled);
  bool enabled() const;
  // True when any bridged or virtual pad currently holds a connected slot.
  bool HasAny();
  // [{slot, vendorId, productId, wireless, battery, virtual, connected, ownerPid?, name?}]
  Json List();
  // Describes the bridge entry holding `slot`, if any.
  bool DescribeSlot(int slot, PadSlotDescription& out);
  // The current state of a bridged/virtual slot (for the controller test); false if none.
  bool Read(int slot, XINPUT_STATE& state);
  // Touchpad state of a bridged/virtual slot; false when the controller has no touchpad.
  bool ReadTouchpad(int slot, TouchpadState& out);
  // Writes a vibration request for the bridged/virtual pad in `slot` (the physical reader
  // forwards it to the controller; a virtual pad's owner reads it from listVirtualPads).
  bool Rumble(int slot, uint16_t left, uint16_t right);

  // Virtual pads. All throw HelperError for invalid input or ownership failures.
  Json CreateVirtualPad(const Json& params, const PadCaller& caller);
  Json UpdateVirtualPad(const Json& params, const PadCaller& caller);
  Json DestroyVirtualPad(const Json& params, const PadCaller& caller);
  Json ListVirtualPads();

  void Shutdown();

 private:
  PadBridge() = default;
};

}  // namespace inputsplit::helper
