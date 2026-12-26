// test_main.cpp — host-side checks for the binary hook protocol. The header is pure C++,
// so this runs without Windows APIs (MSVC on Windows, MinGW on Linux).
#include <cstddef>
#include <cstdio>
#include <cstring>

#include "hook_protocol.h"
#include "hold_repeat.h"
#include "xinput_merge.h"
#include "../helper/hid_reports.h"
#include "../helper/touchpad.h"
#include "../helper/virtual_pad_rules.h"

namespace {

using namespace inputsplit::proto;
using namespace inputsplit::helper;

namespace pad = inputsplit::pad;

int g_failures = 0;

void Expect(bool condition, const char* what) {
  if (!condition) {
    std::printf("FAIL: %s\n", what);
    ++g_failures;
  }
}

template <typename T>
void CheckRoundTrip(MessageType type, const char* name) {
  T message = MakeMessage<T>(type);
  Expect(message.header.magic == kMagic, name);
  Expect(message.header.version == kProtocolVersion, name);
  Expect(message.header.size == sizeof(T), name);
  Expect(ValidateMessage(&message, sizeof(message)) == static_cast<uint16_t>(type), name);
  // Wrong buffer size must be rejected even when the header says otherwise.
  Expect(ValidateMessage(&message, sizeof(message) - 1) == 0, name);
  uint8_t longer[sizeof(T) + 1]{};
  std::memcpy(longer, &message, sizeof(T));
  Expect(ValidateMessage(longer, sizeof(longer)) == 0, name);
}

void CheckRejected(const void* data, uint32_t bytes, const char* what) {
  Expect(ValidateMessage(data, bytes) == 0, what);
}

void CheckPadBridgeLayout() {
  Expect(sizeof(BridgedPad) == 44, "sizeof(BridgedPad) == 44");
  Expect(sizeof(PadBridgeMemory) == 216, "sizeof(PadBridgeMemory) == 216");
  Expect(offsetof(PadBridgeMemory, magic) == 0, "PadBridgeMemory magic at 0");
  Expect(offsetof(PadBridgeMemory, version) == 4, "PadBridgeMemory version at 4");
  Expect(offsetof(PadBridgeMemory, ownerPid) == 8, "PadBridgeMemory ownerPid at 8");
  Expect(offsetof(PadBridgeMemory, generation) == 12, "PadBridgeMemory generation at 12");
  Expect(offsetof(PadBridgeMemory, ownerStartTime) == 16, "PadBridgeMemory ownerStartTime at 16");
  Expect(offsetof(PadBridgeMemory, heartbeat) == 24, "PadBridgeMemory heartbeat at 24");
  Expect(offsetof(PadBridgeMemory, heartbeatIntervalMs) == 32,
         "PadBridgeMemory heartbeatIntervalMs at 32");
  Expect(offsetof(PadBridgeMemory, slots) == 40, "PadBridgeMemory slots at 40");

  Expect(offsetof(BridgedPad, sequence) == 0, "BridgedPad sequence at 0");
  Expect(offsetof(BridgedPad, connected) == 4, "BridgedPad connected at 4");
  Expect(offsetof(BridgedPad, packet) == 8, "BridgedPad packet at 8");
  Expect(offsetof(BridgedPad, buttons) == 12, "BridgedPad buttons at 12");
  Expect(offsetof(BridgedPad, leftTrigger) == 14, "BridgedPad leftTrigger at 14");
  Expect(offsetof(BridgedPad, rightTrigger) == 15, "BridgedPad rightTrigger at 15");
  Expect(offsetof(BridgedPad, thumbLX) == 16, "BridgedPad thumbLX at 16");
  Expect(offsetof(BridgedPad, thumbLY) == 18, "BridgedPad thumbLY at 18");
  Expect(offsetof(BridgedPad, thumbRX) == 20, "BridgedPad thumbRX at 20");
  Expect(offsetof(BridgedPad, thumbRY) == 22, "BridgedPad thumbRY at 22");
  Expect(offsetof(BridgedPad, vendorId) == 24, "BridgedPad vendorId at 24");
  Expect(offsetof(BridgedPad, productId) == 26, "BridgedPad productId at 26");
  Expect(offsetof(BridgedPad, rumbleSequence) == 28, "BridgedPad rumbleSequence at 28");
  Expect(offsetof(BridgedPad, rumbleLeft) == 32, "BridgedPad rumbleLeft at 32");
  Expect(offsetof(BridgedPad, rumbleRight) == 34, "BridgedPad rumbleRight at 34");
  Expect(offsetof(BridgedPad, batteryType) == 36, "BridgedPad batteryType at 36");
  Expect(offsetof(BridgedPad, batteryLevel) == 37, "BridgedPad batteryLevel at 37");
  Expect(offsetof(BridgedPad, wireless) == 38, "BridgedPad wireless at 38");
  Expect(offsetof(BridgedPad, flags) == 39, "BridgedPad flags at 39");
  Expect(offsetof(BridgedPad, ownerPid) == 40, "BridgedPad ownerPid at 40");
  Expect(kPadVirtual == 1u, "kPadVirtual is bit 0");

  // A filled bridge section round-trips through the documented slot layout: sequence,
  // state, ids, battery, flags and owner, with the slot array packed right after the header.
  PadBridgeMemory memory{};
  memory.magic = kPadBridgeMagic;
  memory.version = kProtocolVersion;
  memory.ownerPid = 1234;
  memory.generation = 7;
  memory.heartbeat = 900000;
  memory.heartbeatIntervalMs = 100;
  BridgedPad& slot = memory.slots[2];
  slot.sequence = 1;  // odd: helper is writing
  slot.connected = 1;
  slot.packet = 42;
  slot.buttons = 0x5000;
  slot.leftTrigger = 17;
  slot.rightTrigger = 200;
  slot.thumbLX = -12345;
  slot.thumbLY = 23456;
  slot.thumbRX = -1;
  slot.thumbRY = 32767;
  slot.vendorId = 0x054c;
  slot.productId = 0x09cc;
  slot.rumbleSequence = 3;
  slot.rumbleLeft = 0x4000;
  slot.rumbleRight = 0x2000;
  slot.batteryType = 0x02;
  slot.batteryLevel = 0x03;
  slot.wireless = 1;
  slot.flags = kPadVirtual;
  slot.ownerPid = 4321;
  BridgedPad before{};
  std::memcpy(&before, &memory.slots[2], sizeof(before));
  Expect(before.sequence == 1 && before.connected == 1 && before.packet == 42, "slot write visible");
  Expect(before.buttons == 0x5000 && before.leftTrigger == 17 && before.rightTrigger == 200,
         "slot buttons/triggers");
  Expect(before.thumbLX == -12345 && before.thumbLY == 23456 && before.thumbRX == -1 &&
             before.thumbRY == 32767,
         "slot sticks");
  Expect(before.vendorId == 0x054c && before.productId == 0x09cc, "slot ids");
  Expect(before.rumbleSequence == 3 && before.rumbleLeft == 0x4000 && before.rumbleRight == 0x2000,
         "slot rumble");
  Expect(before.batteryType == 0x02 && before.batteryLevel == 0x03 && before.wireless == 1,
         "slot battery/wireless");
  Expect(before.flags == kPadVirtual && before.ownerPid == 4321, "slot flags/owner");
  // The hook's stale-bridge detection depends on the header fields staying at the front.
  Expect(memory.magic == kPadBridgeMagic && memory.version == kProtocolVersion &&
             memory.ownerPid == 1234 && memory.heartbeat == 900000,
         "header fields independent of slot writes");
}

void CheckTouchpadDecode() {
  // One contact: counter bit 7 clear = down, bits 0..6 = tracking id; 12-bit X/Y.
  TouchContact contact{};
  const uint8_t data[3] = {0xab, 0xcd, 0xef};
  DecodeTouchContact(0x85, data, contact);  // bit 7 set: lifted, id 5
  Expect(!contact.active && contact.id == 5, "touch contact high bit lifts and masks id");
  DecodeTouchContact(0x07, data, contact);  // id 7, finger down
  Expect(contact.active && contact.id == 7, "touch contact low counter is active");
  Expect(contact.x == (0xab | ((0xcd & 0x0f) << 8)), "touch contact packs 12-bit X");
  Expect(contact.y == ((0xcd >> 4) | (0xef << 4)), "touch contact packs 12-bit Y");

  uint8_t pair[8] = {0x00, 0x10, 0x20, 0x30, 0x87, 0x00, 0x00, 0x00};
  TouchpadState state{};
  Expect(ParseTouchContacts(pair, sizeof(pair), 0, state), "two packed contacts decode");
  Expect(state.contacts[0].active && state.contacts[0].id == 0, "contact 1 active");
  Expect(state.contacts[0].x == 0x010 && state.contacts[0].y == 0x302, "contact 1 X/Y");
  Expect(!state.contacts[1].active && state.contacts[1].id == 7, "contact 2 lifted id 7");
  Expect(!ParseTouchContacts(pair, sizeof(pair) - 1, 0, state),
         "truncated contact block is rejected");

  auto putContact = [](uint8_t* report, size_t index, uint8_t counter, uint16_t x, uint16_t y) {
    report[index] = counter;
    report[index + 1] = static_cast<uint8_t>(x & 0xff);
    report[index + 2] = static_cast<uint8_t>(((x >> 8) & 0x0f) | ((y & 0x0f) << 4));
    report[index + 3] = static_cast<uint8_t>(y >> 4);
  };

  uint8_t report[78]{};
  // DualShock 4 USB 0x01: click at byte 7, contacts at 35.
  TouchpadState ds4usb{};
  std::memset(report, 0, sizeof(report));
  report[0] = 0x01;
  report[7] = 0x02;
  putContact(report, 35, 0x03, 0x234, 0x117);
  putContact(report, 39, 0x81, 0x456, 0x789);
  Expect(ParseDs4Touchpad(report, 64, ds4usb), "DS4 USB 0x01 report is recognized");
  Expect(ds4usb.supported && ds4usb.click, "DS4 USB touchpad supported and clicked");
  Expect(ds4usb.width == kDs4TouchWidth && ds4usb.height == kDs4TouchHeight,
         "DS4 touchpad surface is 1920x943");
  Expect(ds4usb.contacts[0].active && ds4usb.contacts[0].id == 3 &&
             ds4usb.contacts[0].x == 0x234 && ds4usb.contacts[0].y == 0x117,
         "DS4 USB contact 1 offset");
  Expect(!ds4usb.contacts[1].active && ds4usb.contacts[1].id == 1 &&
             ds4usb.contacts[1].x == 0x456 && ds4usb.contacts[1].y == 0x789,
         "DS4 USB contact 2 offset");
  // Short non-enhanced report still supports the touchpad but has no contacts.
  report[7] = 0x00;
  std::memset(report + 10, 0, sizeof(report) - 10);
  Expect(ParseDs4Touchpad(report, 10, ds4usb) && ds4usb.supported && !ds4usb.click &&
             !ds4usb.contacts[0].active,
         "DS4 short 0x01 report has no contacts");
  Expect(!ParseDs4Touchpad(report, 9, ds4usb), "DS4 report shorter than 10 bytes is rejected");

  // DualShock 4 Bluetooth 0x11: packet starts 2 bytes later (click byte 9, contacts 37).
  TouchpadState ds4bt{};
  std::memset(report, 0, sizeof(report));
  report[0] = 0x11;
  report[9] = 0x02;
  putContact(report, 37, 0x05, 0x321, 0x654);
  putContact(report, 41, 0x80, 0, 0);
  Expect(ParseDs4Touchpad(report, 78, ds4bt) && ds4bt.click && ds4bt.contacts[0].active &&
             ds4bt.contacts[0].id == 5 && ds4bt.contacts[0].x == 0x321 &&
             ds4bt.contacts[0].y == 0x654,
         "DS4 Bluetooth 0x11 offsets");
  Expect(!ParseDs4Touchpad(report, 11, ds4bt), "DS4 BT report shorter than 12 bytes rejected");

  // DualSense USB 0x01 full (64 bytes): click at 10, contacts at 33.
  TouchpadState ds5usb{};
  std::memset(report, 0, sizeof(report));
  report[0] = 0x01;
  report[10] = 0x02;
  putContact(report, 33, 0x02, 0x111, 0x222);
  putContact(report, 37, 0x82, 0x333, 0x444);
  Expect(ParseDs5Touchpad(report, 64, ds5usb) && ds5usb.supported && ds5usb.click,
         "DualSense USB full touchpad support/click");
  Expect(ds5usb.width == kDs5TouchWidth && ds5usb.height == kDs5TouchHeight,
         "DualSense touchpad surface is 1920x1070");
  Expect(ds5usb.contacts[0].active && ds5usb.contacts[0].x == 0x111 &&
             ds5usb.contacts[0].y == 0x222 && !ds5usb.contacts[1].active &&
             ds5usb.contacts[1].x == 0x333 && ds5usb.contacts[1].y == 0x444,
         "DualSense USB full contact offsets");

  // DualSense USB alternate packet (<= 53 bytes): contacts at 32.
  TouchpadState ds5alt{};
  std::memset(report, 0, sizeof(report));
  report[0] = 0x01;
  report[10] = 0x02;
  putContact(report, 32, 0x04, 0x555, 0x666);
  putContact(report, 36, 0x80, 0, 0);
  Expect(ParseDs5Touchpad(report, 48, ds5alt) && ds5alt.click && ds5alt.contacts[0].active &&
             ds5alt.contacts[0].id == 4 && ds5alt.contacts[0].x == 0x555 &&
             ds5alt.contacts[0].y == 0x666,
         "DualSense USB alternate contact offsets");
  // Simple 10-byte report: click follows the simple button layout at byte 7, no contacts.
  std::memset(report, 0, sizeof(report));
  report[0] = 0x01;
  report[7] = 0x02;
  putContact(report, 32, 0x00, 0x777, 0x111);
  TouchpadState simple{};
  Expect(ParseDs5Touchpad(report, 10, simple) && simple.supported && simple.click &&
             !simple.contacts[0].active,
         "DualSense simple 10-byte report has click but no contacts");
  // Same report id at 78 bytes (simple over Bluetooth) must ignore stale contact bytes too.
  std::memset(report, 0, sizeof(report));
  report[0] = 0x01;
  report[7] = 0x02;
  putContact(report, 32, 0x04, 0x555, 0x666);
  Expect(ParseDs5Touchpad(report, 78, simple) && !simple.contacts[0].active,
         "DualSense simple 78-byte report ignores contact offsets");

  // DualSense Bluetooth 0x31 full (> 54 bytes): click at 11, contacts at 34.
  TouchpadState ds5bt{};
  std::memset(report, 0, sizeof(report));
  report[0] = 0x31;
  report[11] = 0x02;
  putContact(report, 34, 0x01, 0x123, 0x456);
  putContact(report, 38, 0x80, 0, 0);
  Expect(ParseDs5Touchpad(report, 78, ds5bt) && ds5bt.click && ds5bt.contacts[0].active &&
             ds5bt.contacts[0].x == 0x123 && ds5bt.contacts[0].y == 0x456,
         "DualSense Bluetooth 0x31 full offsets");
  // DualSense Bluetooth alternate (<= 54 bytes): contacts at 33.
  TouchpadState ds5btAlt{};
  std::memset(report, 0, sizeof(report));
  report[0] = 0x31;
  report[11] = 0x02;
  putContact(report, 33, 0x06, 0x789, 0x321);
  putContact(report, 37, 0x80, 0, 0);
  Expect(ParseDs5Touchpad(report, 54, ds5btAlt) && ds5btAlt.click &&
             ds5btAlt.contacts[0].active && ds5btAlt.contacts[0].id == 6 &&
             ds5btAlt.contacts[0].x == 0x789 && ds5btAlt.contacts[0].y == 0x321,
         "DualSense Bluetooth 0x31 alternate offsets");
  Expect(!ParseDs5Touchpad(report, 11, ds5btAlt), "DualSense BT report shorter than 12 rejected");
  Expect(!ParseDs4Touchpad(report, 78, ds4usb), "unknown report id is not a touchpad report");
}

struct FakePad {
  uint16_t wButtons = 0;
  uint8_t bLeftTrigger = 0;
  uint8_t bRightTrigger = 0;
  int16_t sThumbLX = 0;
  int16_t sThumbLY = 0;
  int16_t sThumbRX = 0;
  int16_t sThumbRY = 0;
};

void CheckXinputMerge() {
  FakePad merged{};
  FakePad primary{};
  primary.wButtons = 0x1000;
  primary.bLeftTrigger = 200;
  primary.bRightTrigger = 10;
  primary.sThumbLX = 10000;
  primary.sThumbRX = -100;
  pad::MergeGamepad(primary, merged);
  Expect(merged.wButtons == 0x1000 && merged.bLeftTrigger == 200 &&
             merged.bRightTrigger == 10,
         "merge copies first pad");
  Expect(merged.sThumbLX == 10000 && merged.sThumbRX == -100, "merge copies first sticks");

  FakePad secondary{};
  secondary.wButtons = 0x2000 | 0x1000;
  secondary.bLeftTrigger = 120;
  secondary.bRightTrigger = 17;
  secondary.sThumbLX = 9000;
  secondary.sThumbRX = -100;
  pad::MergeGamepad(secondary, merged);
  Expect(merged.wButtons == 0x3000, "merge ORs buttons");
  Expect(merged.bLeftTrigger == 200 && merged.bRightTrigger == 17,
         "merge keeps stronger trigger per side");
  Expect(merged.sThumbLX == 10000 && merged.sThumbRX == -100,
         "merge keeps stronger stick and primary wins exact tie");

  FakePad negative{};
  negative.sThumbLX = -32768;
  FakePad positive{};
  positive.sThumbLX = 32767;
  pad::MergeGamepad(positive, negative);
  Expect(negative.sThumbLX == -32768, "stronger negative stick wins");
  pad::MergeGamepad(negative, positive);
  Expect(positive.sThumbLX == -32768, "negative stick displaces weaker positive stick");

  FakePad diagonal{};
  diagonal.sThumbLX = 20000;
  diagonal.sThumbLY = 20000;
  FakePad axis{};
  axis.sThumbLX = 28000;
  pad::MergeGamepad(diagonal, axis);
  Expect(axis.sThumbLX == 20000 && axis.sThumbLY == 20000,
         "diagonal stick wins on combined magnitude");

  Expect(pad::StickMagnitude<FakePad>(-32768, 0) == 1073741824LL,
         "StickMagnitude squares negative deflection");
  Expect(pad::StickMagnitude<FakePad>(0, 0) == 0, "StickMagnitude zero at centre");

  FakePad a{};
  FakePad b{};
  Expect(pad::SameGamepad(a, b), "identical gamepads compare equal");
  b.sThumbRY = 1;
  Expect(!pad::SameGamepad(a, b), "stick difference is detected");
  b = a;
  b.wButtons = 1;
  Expect(!pad::SameGamepad(a, b), "button difference is detected");
  b = a;
  b.bLeftTrigger = 1;
  Expect(!pad::SameGamepad(a, b), "trigger difference is detected");
}

void CheckDpadRepeat() {
  const uint16_t up = 0x0001;
  const uint16_t face = 0x1000;
  pad::DpadRepeatBit bits[4]{};
  Expect(pad::StepDpadRepeat(bits, static_cast<uint16_t>(up | face), 1000) ==
             static_cast<uint16_t>(up | face),
         "d-pad press passes through with other buttons");
  Expect(pad::StepDpadRepeat(bits, up, 1349) == up, "d-pad hold is untouched before delay");
  Expect(pad::StepDpadRepeat(bits, up, 1350) == 0, "d-pad release begins at delay");
  Expect(pad::StepDpadRepeat(bits, up, 1409) == 0, "d-pad stays released for release window");
  Expect(pad::StepDpadRepeat(bits, up, 1410) == up, "d-pad re-presses after release window");
  Expect(pad::StepDpadRepeat(bits, up, 1539) == up, "d-pad repeat press window");
  Expect(pad::StepDpadRepeat(bits, static_cast<uint16_t>(up | face), 1540) == face,
         "d-pad releases again and leaves other buttons alone");
  Expect(pad::StepDpadRepeat(bits, up, 1600) == up, "d-pad second repeat press");
  Expect(pad::StepDpadRepeat(bits, 0, 1610) == 0, "d-pad physical release passes through");
  Expect(!bits[0].held && !bits[0].releasing, "d-pad release resets state");
  Expect(pad::StepDpadRepeat(bits, up, 1620) == up, "d-pad new press passes through");
  Expect(pad::StepDpadRepeat(bits, up, 1969) == up, "d-pad new hold delayed from new press");
  Expect(pad::StepDpadRepeat(bits, up, 1970) == 0, "d-pad new release at delay");
  pad::ResetDpadRepeat(bits);
  Expect(pad::StepDpadRepeat(bits, up, 3000) == up, "reset repeat state starts fresh");

  pad::DpadRepeatBit two[4]{};
  const uint16_t both = static_cast<uint16_t>(0x0001 | 0x0008);
  Expect(pad::StepDpadRepeat(two, both, 0) == both, "two directions pass through");
  Expect(pad::StepDpadRepeat(two, both, 350) == 0, "two directions repeat together");
  Expect(pad::StepDpadRepeat(two, 0x0008, 410) == 0x0008,
         "released direction clears while the other resumes");
}

void CheckShoulderHoldMarker() {
  const uint16_t lb = pad::kHoldMarkerBit;
  const uint16_t other = 0x2000;
  const uint16_t down = static_cast<uint16_t>(lb | other);
  pad::ShoulderHoldMarker sh{};
  Expect(pad::StepShoulderHoldMarker(sh, down, 0) == down, "LB initial press passes through");
  Expect(sh.held && sh.phase == pad::HoldMarkerPhase::kPassThrough,
         "LB initial press enters pass-through");
  Expect(pad::StepShoulderHoldMarker(sh, down, 649) == down,
         "LB tap below confirm time stays untouched");
  Expect(pad::StepShoulderHoldMarker(sh, down, 650) == other,
         "LB first gap begins at confirm time");
  Expect(sh.phase == pad::HoldMarkerPhase::kGap1, "LB enters first gap");
  Expect(pad::StepShoulderHoldMarker(sh, down, 739) == other,
         "LB stays released for the first gap");
  Expect(pad::StepShoulderHoldMarker(sh, down, 740) == down,
         "first LB marker pulse is reported on its transition poll");
  Expect(sh.phase == pad::HoldMarkerPhase::kPulse1, "LB enters first pulse");
  Expect(pad::StepShoulderHoldMarker(sh, down, 829) == down,
         "LB pulse stays down for the pulse window");
  Expect(pad::StepShoulderHoldMarker(sh, down, 830) == other,
         "LB second gap begins after the pulse");
  Expect(sh.phase == pad::HoldMarkerPhase::kGap2, "LB enters second gap");
  Expect(pad::StepShoulderHoldMarker(sh, down, 919) == other,
         "LB stays released for the second gap");
  Expect(pad::StepShoulderHoldMarker(sh, down, 920) == down,
         "second LB marker pulse is reported on its transition poll");
  Expect(sh.phase == pad::HoldMarkerPhase::kRepress, "LB enters re-press hold");
  Expect(pad::StepShoulderHoldMarker(sh, down, 2000) == down,
         "LB stays down until physical release");
  Expect(pad::StepShoulderHoldMarker(sh, other, 2010) == other,
         "LB physical release passes through");
  Expect(!sh.held && sh.phase == pad::HoldMarkerPhase::kPassThrough,
         "LB physical release resets hold state");
  Expect(pad::StepShoulderHoldMarker(sh, down, 2020) == down,
         "new LB press starts fresh pass-through");
  Expect(pad::StepShoulderHoldMarker(sh, down, 2669) == down,
         "new LB hold waits for confirm time");
  Expect(pad::StepShoulderHoldMarker(sh, down, 2670) == other,
         "new LB hold gaps using the new press timestamp");

  pad::ShoulderHoldMarker slow{};
  Expect(pad::StepShoulderHoldMarker(slow, down, 0) == down, "slow poll press passes through");
  Expect(pad::StepShoulderHoldMarker(slow, down, 700) == other,
         "slow poll enters first gap");
  Expect(pad::StepShoulderHoldMarker(slow, down, 800) == down,
         "slow poll delivers first pulse on gap expiry");
  Expect(pad::StepShoulderHoldMarker(slow, down, 900) == other,
         "slow poll returns to second gap");
  Expect(pad::StepShoulderHoldMarker(slow, down, 1000) == down,
         "slow poll delivers second pulse on gap expiry");
  Expect(pad::StepShoulderHoldMarker(slow, down, 1300) == down,
         "slow poll leaves LB held after re-press");
}

void PutContact(uint8_t* report, size_t index, uint8_t counter, uint16_t x, uint16_t y) {
  report[index] = counter;
  report[index + 1] = static_cast<uint8_t>(x & 0xff);
  report[index + 2] = static_cast<uint8_t>(((x >> 8) & 0x0f) | ((y & 0x0f) << 4));
  report[index + 3] = static_cast<uint8_t>(y >> 4);
}

void CheckHidReports() {
  Kind kind = Kind::DualShock3;
  Expect(KindOf(0x054c, 0x0268, kind) && kind == Kind::DualShock3, "DS3 vendor/product");
  Expect(KindOf(0x054c, 0x05c4, kind) && kind == Kind::DualShock4, "DS4 05c4 vendor/product");
  Expect(KindOf(0x054c, 0x09cc, kind) && kind == Kind::DualShock4, "DS4 09cc vendor/product");
  Expect(KindOf(0x054c, 0x0ba0, kind) && kind == Kind::DualShock4, "DS4 0ba0 vendor/product");
  Expect(KindOf(0x054c, 0x0ce6, kind) && kind == Kind::DualSense, "DualSense 0ce6 vendor/product");
  Expect(KindOf(0x054c, 0x0df2, kind) && kind == Kind::DualSense, "DualSense 0df2 vendor/product");
  Expect(KindOf(0x057e, 0x2009, kind) && kind == Kind::SwitchPro, "Switch Pro vendor/product");
  Expect(!KindOf(0x045e, 0x028e, kind), "Xbox pad is not a bridged HID kind");
  Expect(std::strcmp(KindName(Kind::DualSense), "DualSense") == 0, "kind name for DualSense");

  uint8_t report[78]{};
  PadReportState pad{};
  TouchpadState touch{};

  // DualShock 4 USB 0x01.
  std::memset(report, 0, sizeof(report));
  report[0] = 0x01;
  report[1] = 0x80;
  report[2] = 0x00;
  report[3] = 0xff;
  report[4] = 0x80;
  report[5] = static_cast<uint8_t>(0x02 | 0x10 | 0x20 | 0x40 | 0x80);  // hat right + face
  report[6] = static_cast<uint8_t>(0x01 | 0x02 | 0x10 | 0x20 | 0x40 | 0x80);
  report[7] = 0x03;  // guide + touchpad click
  report[8] = 17;
  report[9] = 200;
  PutContact(report, 35, 0x03, 0x234, 0x117);
  PutContact(report, 39, 0x81, 0x456, 0x789);
  Expect(ParseReport(Kind::DualShock4, report, 64, pad, touch), "DS4 USB report parsed");
  Expect(pad.buttons == static_cast<uint16_t>(kPadDpadRight | kPadX | kPadA | kPadB | kPadY |
                                             kPadLeftShoulder | kPadRightShoulder | kPadBack |
                                             kPadStart | kPadLeftThumb | kPadRightThumb |
                                             kPadGuide),
         "DS4 USB buttons and guide");
  Expect(pad.leftTrigger == 17 && pad.rightTrigger == 200, "DS4 USB triggers");
  Expect(pad.thumbLX == 128 && pad.thumbLY == 32767 && pad.thumbRX == 32767 &&
             pad.thumbRY == -129,
         "DS4 USB sticks");
  Expect(touch.supported && touch.click && touch.width == kDs4TouchWidth &&
             touch.height == kDs4TouchHeight,
         "DS4 USB touchpad metadata");
  Expect(touch.contacts[0].active && touch.contacts[0].id == 3 &&
             touch.contacts[0].x == 0x234 && touch.contacts[0].y == 0x117,
         "DS4 USB decoded through ParseReport");
  Expect(!touch.contacts[1].active && touch.contacts[1].id == 1, "DS4 USB second contact lifted");

  // DualShock 4 Bluetooth 0x11.
  std::memset(report, 0, sizeof(report));
  report[0] = 0x11;
  report[3] = 0x80;
  report[4] = 0x80;
  report[5] = 0x80;
  report[6] = 0x80;
  report[7] = static_cast<uint8_t>(0x08 | 0x20);  // neutral hat + cross -> A
  report[8] = 0x01;  // LB
  report[9] = 0x03;  // guide + touchpad click
  report[10] = 9;
  report[11] = 250;
  PutContact(report, 37, 0x05, 0x321, 0x654);
  PutContact(report, 41, 0x80, 0, 0);
  Expect(ParseReport(Kind::DualShock4, report, 78, pad, touch), "DS4 BT report parsed");
  Expect(pad.buttons == static_cast<uint16_t>(kPadA | kPadLeftShoulder | kPadGuide),
         "DS4 BT buttons");
  Expect(pad.leftTrigger == 9 && pad.rightTrigger == 250, "DS4 BT triggers");
  Expect(pad.thumbLX == 128 && pad.thumbLY == -129, "DS4 BT sticks");
  Expect(touch.click && touch.contacts[0].active && touch.contacts[0].id == 5 &&
             touch.contacts[0].x == 0x321 && touch.contacts[0].y == 0x654,
         "DS4 BT touchpad offsets");
  Expect(!ParseReport(Kind::DualShock4, report, 11, pad, touch),
         "DS4 BT report shorter than 12 bytes rejected");

  // Invalid / short reports.
  std::memset(report, 0, sizeof(report));
  report[0] = 0x99;
  Expect(!ParseReport(Kind::DualShock4, report, 64, pad, touch), "DS4 unknown report id rejected");
  Expect(!ParseReport(Kind::DualSense, report, 64, pad, touch),
         "DualSense unknown report id rejected");
  report[0] = 0x01;
  Expect(!ParseReport(Kind::DualShock4, report, 9, pad, touch), "report shorter than 10 rejected");
  Expect(!ParseReport(Kind::DualShock4, nullptr, 64, pad, touch), "null report rejected");

  // DualShock 3: 20-byte report 0x01, sticks 6..9, buttons 2/3, PS at 4, triggers 18/19.
  std::memset(report, 0, sizeof(report));
  report[0] = 0x01;
  report[1] = 0x00;
  report[2] = static_cast<uint8_t>(0x01 | 0x10);
  report[3] = static_cast<uint8_t>(0x02 | 0x40);
  report[4] = 0x01;
  report[6] = 0x80;
  report[7] = 0x80;
  report[8] = 0x80;
  report[9] = 0x80;
  report[18] = 5;
  report[19] = 200;
  Expect(ParseReport(Kind::DualShock3, report, 20, pad, touch), "DS3 report parsed");
  Expect(pad.buttons ==
             static_cast<uint16_t>(kPadBack | kPadDpadUp | kPadLeftShoulder | kPadA | kPadGuide),
         "DS3 buttons");
  Expect(pad.leftTrigger == 5 && pad.rightTrigger == 200, "DS3 triggers");
  Expect(pad.thumbLX == 128 && pad.thumbRY == -129, "DS3 sticks");
  PadReportState shortPad{};
  Expect(ParseReport(Kind::DualShock3, report, 10, shortPad, touch) &&
             shortPad.leftTrigger == 0 && shortPad.rightTrigger == 0 &&
             shortPad.buttons == pad.buttons,
         "DS3 short report omits triggers but parses sticks/buttons");
  report[1] = 0xff;
  Expect(!ParseReport(Kind::DualShock3, report, 20, pad, touch), "DS3 report 0xff rejected");

  // DualSense USB full 64-byte 0x01: sticks/triggers 1..6, face 8, shoulders 9, PS 10.
  std::memset(report, 0, sizeof(report));
  report[0] = 0x01;
  report[1] = 0x80;
  report[2] = 0x80;
  report[3] = 0x80;
  report[4] = 0x80;
  report[5] = 12;
  report[6] = 34;
  report[8] = static_cast<uint8_t>(0x02 | 0x40);  // hat right + circle -> B
  report[9] = static_cast<uint8_t>(0x02 | 0x10);  // RB + create -> Back
  report[10] = 0x03;                              // guide + touchpad click
  PutContact(report, 33, 0x02, 0x111, 0x222);
  PutContact(report, 37, 0x82, 0x333, 0x444);
  Expect(ParseReport(Kind::DualSense, report, 64, pad, touch), "DualSense USB full parsed");
  Expect(pad.buttons == static_cast<uint16_t>(kPadDpadRight | kPadB | kPadRightShoulder |
                                             kPadBack | kPadGuide),
         "DualSense USB full buttons");
  Expect(pad.leftTrigger == 12 && pad.rightTrigger == 34, "DualSense USB full triggers");
  Expect(pad.thumbLX == 128 && pad.thumbRY == -129, "DualSense USB full sticks");
  Expect(touch.click && touch.contacts[0].active && touch.contacts[0].x == 0x111 &&
             touch.contacts[0].y == 0x222 && !touch.contacts[1].active,
         "DualSense USB full touchpad");

  // DualSense simple 10-byte 0x01 follows the short layout.
  std::memset(report, 0, sizeof(report));
  report[0] = 0x01;
  report[1] = 0x80;
  report[2] = 0x80;
  report[3] = 0x80;
  report[4] = 0x80;
  report[5] = static_cast<uint8_t>(0x08 | 0x20);  // neutral hat + cross -> A
  report[6] = 0x01;  // LB
  report[7] = 0x01;  // guide
  report[8] = 44;
  report[9] = 55;
  Expect(ParseReport(Kind::DualSense, report, 10, pad, touch), "DualSense simple 10-byte parsed");
  Expect(pad.buttons == static_cast<uint16_t>(kPadA | kPadLeftShoulder | kPadGuide),
         "DualSense simple buttons");
  Expect(pad.leftTrigger == 44 && pad.rightTrigger == 55, "DualSense simple triggers");
  Expect(touch.supported && !touch.click && !touch.contacts[0].active,
         "DualSense simple touchpad has no contacts");
  PutContact(report, 32, 0x04, 0x555, 0x666);
  Expect(ParseReport(Kind::DualSense, report, 78, pad, touch), "DualSense simple 78-byte parsed");
  Expect(pad.buttons == static_cast<uint16_t>(kPadA | kPadLeftShoulder | kPadGuide) &&
             !touch.contacts[0].active,
         "DualSense simple 78-byte ignores contact bytes");

  // DualSense Bluetooth 0x31 full 78 bytes: sticks 2..5, triggers 6/7, face 9, shoulders 10, PS 11.
  std::memset(report, 0, sizeof(report));
  report[0] = 0x31;
  report[2] = 0x80;
  report[3] = 0x80;
  report[4] = 0x80;
  report[5] = 0x80;
  report[6] = 66;
  report[7] = 77;
  report[9] = static_cast<uint8_t>(0x08 | 0x10);  // neutral hat + square -> X
  report[10] = 0x02; // RB
  report[11] = 0x03; // guide + click
  PutContact(report, 34, 0x01, 0x123, 0x456);
  PutContact(report, 38, 0x80, 0, 0);
  Expect(ParseReport(Kind::DualSense, report, 78, pad, touch), "DualSense BT full parsed");
  Expect(pad.buttons == static_cast<uint16_t>(kPadX | kPadRightShoulder | kPadGuide),
         "DualSense BT full buttons");
  Expect(pad.leftTrigger == 66 && pad.rightTrigger == 77, "DualSense BT full triggers");
  Expect(touch.click && touch.contacts[0].active && touch.contacts[0].x == 0x123 &&
             touch.contacts[0].y == 0x456,
         "DualSense BT full touchpad");
  // Alternate BT report <= 54 bytes: contacts at 33.
  PutContact(report, 33, 0x06, 0x789, 0x321);
  PutContact(report, 37, 0x80, 0, 0);
  Expect(ParseReport(Kind::DualSense, report, 54, pad, touch), "DualSense BT alternate parsed");
  Expect(touch.click && touch.contacts[0].active && touch.contacts[0].id == 6 &&
             touch.contacts[0].x == 0x789 && touch.contacts[0].y == 0x321,
         "DualSense BT alternate touchpad offsets");
  Expect(!ParseReport(Kind::DualSense, report, 11, pad, touch),
         "DualSense BT report shorter than 12 bytes rejected");

  // Switch Pro simple 0x3F report.
  std::memset(report, 0, sizeof(report));
  report[0] = 0x3F;
  report[1] = static_cast<uint8_t>(0x01 | 0x10 | 0x40 | 0x80);  // A, LB, ZL, ZR
  report[2] = static_cast<uint8_t>(0x01 | 0x10);                // Back, guide
  report[3] = 2;                                                // hat right
  report[4] = 0x00;
  report[5] = 0x80;  // u16(4) = 0x8000 -> LX 0
  report[6] = 0x00;
  report[7] = 0x00;  // u16(6) = 0 -> LY 32767
  report[8] = 0xff;
  report[9] = 0xff;  // u16(8) = 0xffff -> RX 32767
  report[10] = 0x00;
  report[11] = 0x80;  // u16(10) = 0x8000 -> RY -1
  Expect(ParseReport(Kind::SwitchPro, report, 12, pad, touch), "Switch 0x3F report parsed");
  Expect(pad.buttons ==
             static_cast<uint16_t>(kPadA | kPadLeftShoulder | kPadBack | kPadGuide | kPadDpadRight),
         "Switch 0x3F buttons");
  Expect(pad.leftTrigger == 255 && pad.rightTrigger == 255, "Switch 0x3F triggers");
  Expect(pad.thumbLX == 0 && pad.thumbLY == 32767 && pad.thumbRX == 32767 && pad.thumbRY == -1,
         "Switch 0x3F sticks");

  // Switch Pro full 0x30 report.
  std::memset(report, 0, sizeof(report));
  report[0] = 0x30;
  report[3] = static_cast<uint8_t>(0x04 | 0x40 | 0x80);  // B->A, RB, ZR
  report[4] = static_cast<uint8_t>(0x02 | 0x10);          // Start, guide
  report[5] = static_cast<uint8_t>(0x08 | 0x40 | 0x80);  // dpad left, LB, ZL
  report[6] = 0x00;
  report[7] = 0x08;  // LX raw 2048 -> 0, LY raw 0 (up) -> 32767
  report[8] = 0x00;
  report[9] = 0xff;
  report[10] = 0xff;
  report[11] = 0xff;  // RX raw 4095 -> 32752, RY raw 4095 (down) -> -32752
  Expect(ParseReport(Kind::SwitchPro, report, 12, pad, touch), "Switch 0x30 report parsed");
  Expect(pad.buttons == static_cast<uint16_t>(kPadA | kPadRightShoulder | kPadStart | kPadGuide |
                                             kPadDpadLeft | kPadLeftShoulder),
         "Switch 0x30 buttons");
  Expect(pad.leftTrigger == 255 && pad.rightTrigger == 255, "Switch 0x30 triggers");
  Expect(pad.thumbLX == 0 && pad.thumbLY == 32767 && pad.thumbRX == 32752 &&
             pad.thumbRY == -32752,
         "Switch 0x30 sticks (up is positive on both Y axes)");
  // All four sticks centred (raw 2048) read exactly zero.
  report[6] = 0x00;
  report[7] = 0x08;
  report[8] = 0x80;
  report[9] = 0x00;
  report[10] = 0x08;
  report[11] = 0x80;
  Expect(ParseReport(Kind::SwitchPro, report, 12, pad, touch) && pad.thumbLX == 0 &&
             pad.thumbLY == 0 && pad.thumbRX == 0 && pad.thumbRY == 0,
         "Switch 0x30 sticks centred");
  Expect(!ParseReport(Kind::SwitchPro, report, 11, pad, touch),
         "Switch 0x30 report shorter than 12 bytes rejected");
  report[0] = 0x3F;
  Expect(!ParseReport(Kind::SwitchPro, report, 11, pad, touch),
         "Switch 0x3F report shorter than 12 bytes rejected");
  report[0] = 0x99;
  Expect(!ParseReport(Kind::SwitchPro, report, 12, pad, touch),
         "Switch unknown report id rejected");

  // Battery decoding.
  int percent = -1;
  Expect(ParseDs4Battery(0x07, percent) && percent == 75, "DS4 battery level 7 -> 75%");
  Expect(ParseDs4Battery(0x1a, percent) && percent == 100, "DS4 charging caps at 100%");
  Expect(!ParseDs4Battery(0x1c, percent), "DS4 charging level above 11 rejected");
  Expect(ParseDs4Battery(0x0f, percent) && percent == 100, "DS4 level 15 caps at 100%");

  Expect(ParseDs5BatteryByte(0x05, percent) && percent == 55, "DS5 status 0 level 5 -> 55%");
  Expect(ParseDs5BatteryByte(0x15, percent) && percent == 55, "DS5 status 1 level 5 -> 55%");
  Expect(ParseDs5BatteryByte(0x25, percent) && percent == 100, "DS5 status 2 reports 100%");
  Expect(!ParseDs5BatteryByte(0x1c, percent), "DS5 level 0x0c means not reporting");
  Expect(!ParseDs5BatteryByte(0x30, percent), "DS5 unknown status rejected");

  std::memset(report, 0, sizeof(report));
  report[0] = 0x01;
  report[30] = 0x07;
  Expect(BatteryFromReport(Kind::DualShock4, report, 31, percent) && percent == 75,
         "DS4 USB battery at byte 30");
  Expect(!BatteryFromReport(Kind::DualShock4, report, 30, percent),
         "DS4 USB battery requires byte 30");
  report[0] = 0x11;
  report[32] = 0x06;
  Expect(BatteryFromReport(Kind::DualShock4, report, 33, percent) && percent == 65,
         "DS4 BT battery at byte 32");
  Expect(!BatteryFromReport(Kind::DualShock4, report, 32, percent),
         "DS4 BT battery requires byte 32");
  Expect(!BatteryFromReport(Kind::DualShock3, report, 64, percent) &&
             !BatteryFromReport(Kind::SwitchPro, report, 64, percent),
         "DS3 and Switch report no battery byte");

  std::memset(report, 0, sizeof(report));
  report[0] = 0x31;
  report[31] = 0x13;  // status 1 level 3 -> 35%
  report[54] = 0x25;  // status 2 -> 100%
  Expect(BatteryFromReport(Kind::DualSense, report, 55, percent) && percent == 100,
         "DualSense BT full battery at byte 54");
  Expect(BatteryFromReport(Kind::DualSense, report, 54, percent) && percent == 35,
         "DualSense BT alternate battery at byte 31");
  Expect(BatteryFromReport(Kind::DualSense, report, 32, percent) && percent == 35,
         "DualSense BT alternate battery minimum length");
  Expect(!BatteryFromReport(Kind::DualSense, report, 31, percent),
         "DualSense BT alternate battery too short rejected");

  std::memset(report, 0, sizeof(report));
  report[0] = 0x01;
  report[30] = 0x01;  // status 0 level 1 -> 15%
  report[53] = 0x22;  // status 2 -> 100%
  Expect(BatteryFromReport(Kind::DualSense, report, 64, percent) && percent == 100,
         "DualSense USB full battery at byte 53");
  Expect(BatteryFromReport(Kind::DualSense, report, 54, percent) && percent == 100,
         "DualSense USB full battery length 54");
  Expect(BatteryFromReport(Kind::DualSense, report, 53, percent) && percent == 15,
         "DualSense USB alternate battery at byte 30");
  Expect(BatteryFromReport(Kind::DualSense, report, 10 + 21, percent) && percent == 15,
         "DualSense USB alternate battery minimum length");
  Expect(!BatteryFromReport(Kind::DualSense, report, 30, percent),
         "DualSense USB alternate battery too short rejected");
  Expect(!BatteryFromReport(Kind::DualSense, report, 10, percent) &&
             !BatteryFromReport(Kind::DualSense, report, 78, percent),
         "DualSense simple reports have no battery byte");
  Expect(!BatteryFromReport(Kind::DualShock4, nullptr, 0, percent),
         "null battery report rejected");
}

void CheckVirtualPadRules() {
  Expect(!IsValidTouchpadDimension(0), "touchpad width 0 rejected");
  Expect(IsValidTouchpadDimension(1) && IsValidTouchpadDimension(4096),
         "touchpad dimension bounds accepted");
  Expect(!IsValidTouchpadDimension(4097) && !IsValidTouchpadDimension(-1),
         "touchpad dimension out of range rejected");
  Expect(IsValidTouchContactId(0) && IsValidTouchContactId(127) &&
             !IsValidTouchContactId(128) && !IsValidTouchContactId(-1),
         "touch contact id bounds");
  Expect(IsValidTouchContactCoordinate(0) && IsValidTouchContactCoordinate(4095) &&
             !IsValidTouchContactCoordinate(4096) && !IsValidTouchContactCoordinate(-1),
         "touch contact coordinate bounds");
  Expect(IsValidTouchContactCount(0) && IsValidTouchContactCount(1) &&
             IsValidTouchContactCount(2) && !IsValidTouchContactCount(3),
         "touch contact count bounds");
  Expect(IsValidProcessId(1) && IsValidProcessId(0xffffffffLL) && !IsValidProcessId(0) &&
             !IsValidProcessId(-5) && !IsValidProcessId(0x100000000LL),
         "process id range");
  Expect(ExplicitOwnerMatches(1234, 1234), "matching explicit owner accepted");
  Expect(!ExplicitOwnerMatches(1234, 1235), "mismatched explicit owner rejected");
  Expect(!ExplicitOwnerMatches(0x100000001LL, 1),
         "ownerPid above 32 bits is rejected, not truncated");
  Expect(!ExplicitOwnerMatches(0x100000000LL, 0), "ownerPid 2^32 rejected");
  Expect(ExplicitOwnerMatches(0xffffffffLL, 0xffffffffu), "maximum pid matches");
  Expect(!ExplicitOwnerMatches(0, 0) && !ExplicitOwnerMatches(-1, 0xffffffffu),
         "zero and negative ownerPid rejected");
}

}  // namespace

int main() {
  CheckRoundTrip<HelloMessage>(MessageType::Hello, "hello");
  CheckRoundTrip<ConfigureMessage>(MessageType::Configure, "configure");
  CheckRoundTrip<DisableMessage>(MessageType::Disable, "disable");
  CheckRoundTrip<HeartbeatMessage>(MessageType::Heartbeat, "heartbeat");
  CheckRoundTrip<StatusMessage>(MessageType::Status, "status");
  CheckRoundTrip<LogMessage>(MessageType::Log, "log");
  CheckRoundTrip<FrameStatsMessage>(MessageType::FrameStats, "frame stats");
  CheckRoundTrip<TuningMessage>(MessageType::Tuning, "tuning");

  Expect(ValidateMessage(nullptr, 0) == 0, "empty buffer");
  const auto heartbeat = MakeMessage<HeartbeatMessage>(MessageType::Heartbeat);
  CheckRejected(&heartbeat, sizeof(Header) - 1, "shorter than a header");

  auto badMagic = heartbeat;
  badMagic.header.magic ^= 1;
  CheckRejected(&badMagic, sizeof(badMagic), "wrong magic");

  auto badVersion = heartbeat;
  badVersion.header.version = kProtocolVersion - 1;
  CheckRejected(&badVersion, sizeof(badVersion), "older protocol version");

  auto badSize = heartbeat;
  badSize.header.size += 1;
  CheckRejected(&badSize, sizeof(badSize), "header size differs from buffer size");

  auto unknownType = heartbeat;
  unknownType.header.type = 99;
  CheckRejected(&unknownType, sizeof(unknownType), "unknown message type");

  auto mismatchedType = MakeMessage<HeartbeatMessage>(MessageType::Status);
  CheckRejected(&mismatchedType, sizeof(mismatchedType), "type does not match payload size");

  CheckPadBridgeLayout();
  CheckTouchpadDecode();
  CheckXinputMerge();
  CheckDpadRepeat();
  CheckShoulderHoldMarker();
  CheckHidReports();
  CheckVirtualPadRules();

  if (g_failures != 0) {
    std::printf("%d check(s) failed\n", g_failures);
    return 1;
  }
  std::printf("native protocol tests passed\n");
  return 0;
}
