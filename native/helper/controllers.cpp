#include "controllers.h"

#include <windows.h>
#include <xinput.h>
#include <setupapi.h>
// Older MinGW headers declare the HID functions without C linkage.
extern "C" {
#include <hidsdi.h>
}

#include <algorithm>
#include <atomic>
#include <chrono>
#include <condition_variable>
#include <cstdint>
#include <mutex>
#include <thread>
#include <vector>

#include "pad_bridge.h"

namespace inputsplit::helper {
namespace {

using GetStateFn = DWORD(WINAPI*)(DWORD, XINPUT_STATE*);
using GetCapabilitiesFn = DWORD(WINAPI*)(DWORD, DWORD, XINPUT_CAPABILITIES*);
using GetBatteryFn = DWORD(WINAPI*)(DWORD, BYTE, XINPUT_BATTERY_INFORMATION*);
using SetStateFn = DWORD(WINAPI*)(DWORD, XINPUT_VIBRATION*);

// XInputGetCapabilitiesEx (xinput1_4 ordinal 108): the documented capabilities plus the
// controller's USB ids. Undocumented, but stable since Windows 8 (SDL relies on it too).
struct XInputCapabilitiesEx {
  XINPUT_CAPABILITIES capabilities;
  WORD vendorId;
  WORD productId;
  WORD versionNumber;
  WORD unknown1;
  DWORD unknown2;
};
using GetCapabilitiesExFn = DWORD(WINAPI*)(DWORD, DWORD, DWORD, XInputCapabilitiesEx*);

struct XInputApi {
  GetStateFn getState = nullptr;
  GetStateFn getStateEx = nullptr;  // ordinal 100: also reports the Guide button
  GetCapabilitiesFn getCapabilities = nullptr;
  GetCapabilitiesExFn getCapabilitiesEx = nullptr;  // ordinal 108, xinput1_4 only
  GetBatteryFn getBattery = nullptr;
  SetStateFn setState = nullptr;
} g_api;

constexpr WORD kGuideButton = 0x0400;  // only reported by XInputGetStateEx

struct SlotInfo {
  bool connected = false;
  bool capsRead = false;  // static fields below are populated for this connection
  BYTE subType = 0;
  WORD flags = 0;
  WORD vendorId = 0;  // 0 = not reported
  WORD productId = 0;
  BYTE batteryType = BATTERY_TYPE_DISCONNECTED;
  BYTE batteryLevel = BATTERY_LEVEL_EMPTY;
  bool hasBattery = false;

  bool operator==(const SlotInfo& o) const {
    return connected == o.connected && subType == o.subType && flags == o.flags &&
           vendorId == o.vendorId && productId == o.productId &&
           batteryType == o.batteryType && batteryLevel == o.batteryLevel &&
           hasBattery == o.hasBattery;
  }
  bool operator!=(const SlotInfo& o) const { return !(*this == o); }
};

std::mutex g_mutex;
std::condition_variable g_wake;
std::condition_variable g_presenceDone;
uint64_t g_presenceEpoch = 0;  // completed presence passes; List waits for the next one
SlotInfo g_slots[XUSER_MAX_COUNT];
struct HidPad {
  WORD vendorId;
  WORD productId;
  bool operator==(const HidPad& other) const {
    return vendorId == other.vendorId && productId == other.productId;
  }
};
std::vector<HidPad> g_hidPads;
int g_testSlot = -1;
bool g_running = false;
bool g_anyPad = false;  // any XInput, bridged or virtual pad connected
std::atomic<bool> g_refreshRequested{false};
std::thread g_thread;

// Caller holds g_mutex. Controller lock -> pad bridge lock is the established order.
bool AnyPadLocked() {
  for (int slot = 0; slot < XUSER_MAX_COUNT; ++slot) {
    if (g_slots[slot].connected) return true;
  }
  return PadBridge::Instance().HasAny();
}

// Controller shortcuts on any controller: hold LB + RB (both bumpers), then tap:
//   View (Back / Select): start or stop isolation ("gamepadHotkey")
//   Menu (Start): show or hide the FPS and latency overlay ("overlayHotkey")
// The tap fires on its rising edge while the bumpers were already down on the previous poll,
// so a button held before the bumpers (or all three pressed at once) never triggers.
constexpr WORD kShortcutChord = XINPUT_GAMEPAD_LEFT_SHOULDER | XINPUT_GAMEPAD_RIGHT_SHOULDER;
struct Shortcut {
  WORD tap;
  const char* event;
};
constexpr Shortcut kShortcuts[] = {
    {XINPUT_GAMEPAD_BACK, "gamepadHotkey"},
    {XINPUT_GAMEPAD_START, "overlayHotkey"},
};
constexpr size_t kShortcutCount = sizeof(kShortcuts) / sizeof(kShortcuts[0]);
// 30 Hz is well inside a human button tap and halves idle shortcut wakeups.
constexpr auto kHotkeyPollMs = std::chrono::milliseconds(33);
// With no controller connected, polling every empty XInput slot is the only idle cost
// (each probe enters the driver), so it backs off until something is found.
constexpr auto kPresenceIdleInterval = std::chrono::seconds(3);
constexpr auto kPresenceActiveInterval = std::chrono::seconds(1);
bool g_shortcutEnabled[kShortcutCount] = {};

bool AnyShortcutEnabled() {
  for (bool enabled : g_shortcutEnabled) {
    if (enabled) return true;
  }
  return false;
}

struct HotkeyTracker {
  bool chordHeld = false;  // bumpers were down on the previous poll
  bool tapHeld = false;    // tap button was down on the previous poll
};

std::atomic<unsigned> g_rumbleGeneration{0};

const char* SubTypeName(BYTE subType) {
  switch (subType) {
    case XINPUT_DEVSUBTYPE_GAMEPAD: return "gamepad";
    case XINPUT_DEVSUBTYPE_WHEEL: return "wheel";
    case XINPUT_DEVSUBTYPE_ARCADE_STICK: return "arcadeStick";
    case 0x04 /* XINPUT_DEVSUBTYPE_FLIGHT_STICK (misspelled in MinGW headers) */:
      return "flightStick";
    case XINPUT_DEVSUBTYPE_DANCE_PAD: return "dancePad";
    case XINPUT_DEVSUBTYPE_GUITAR:
    case XINPUT_DEVSUBTYPE_GUITAR_ALTERNATE:
    case XINPUT_DEVSUBTYPE_GUITAR_BASS: return "guitar";
    case XINPUT_DEVSUBTYPE_DRUM_KIT: return "drumKit";
    case XINPUT_DEVSUBTYPE_ARCADE_PAD: return "arcadePad";
    default: return "unknown";
  }
}

const char* BatteryTypeName(BYTE type) {
  switch (type) {
    case BATTERY_TYPE_WIRED: return "wired";
    case BATTERY_TYPE_ALKALINE: return "alkaline";
    case BATTERY_TYPE_NIMH: return "nimh";
    case BATTERY_TYPE_DISCONNECTED: return "disconnected";
    default: return "unknown";
  }
}

const char* BatteryLevelName(BYTE level) {
  switch (level) {
    case BATTERY_LEVEL_EMPTY: return "empty";
    case BATTERY_LEVEL_LOW: return "low";
    case BATTERY_LEVEL_MEDIUM: return "medium";
    default: return "full";
  }
}

// XINPUT_CAPS_WIRELESS (0x0002) is only set by first-party wireless transports. Third-party
// 2.4 GHz USB transmitters (Turtle Beach Stealth Ultra, 10f5:7070) enumerate as wired XInput
// devices with flags 0 while the pad itself runs on its battery, which GIP still reports as
// NiMH or alkaline. A wired connection reports BATTERY_TYPE_WIRED instead.
bool IsWireless(const SlotInfo& info) {
  if ((info.flags & 0x0002) != 0) return true;
  return info.hasBattery &&
         (info.batteryType == BATTERY_TYPE_ALKALINE || info.batteryType == BATTERY_TYPE_NIMH);
}

SlotInfo ReadSlot(DWORD slot, bool withDetails, const SlotInfo& previous) {
  SlotInfo info;
  XINPUT_STATE state{};
  info.connected = g_api.getState(slot, &state) == ERROR_SUCCESS;
  if (!info.connected) return info;
  // Capabilities and battery do not change while the pad stays connected; only ask for
  // them on connect and on the periodic detail pass. Steady-state presence is one cheap
  // XInputGetState per connected slot.
  if (!withDetails && previous.connected && previous.capsRead) {
    info.capsRead = true;
    info.subType = previous.subType;
    info.flags = previous.flags;
    info.vendorId = previous.vendorId;
    info.productId = previous.productId;
    info.hasBattery = previous.hasBattery;
    info.batteryType = previous.batteryType;
    info.batteryLevel = previous.batteryLevel;
    return info;
  }
  info.capsRead = true;
  XINPUT_CAPABILITIES caps{};
  if (g_api.getCapabilities(slot, XINPUT_FLAG_GAMEPAD, &caps) == ERROR_SUCCESS) {
    info.subType = caps.SubType;
    info.flags = caps.Flags;
  }
  XInputCapabilitiesEx capsEx{};
  if (g_api.getCapabilitiesEx != nullptr &&
      g_api.getCapabilitiesEx(1, slot, XINPUT_FLAG_GAMEPAD, &capsEx) == ERROR_SUCCESS) {
    info.vendorId = capsEx.vendorId;
    info.productId = capsEx.productId;
  }
  if (withDetails && g_api.getBattery != nullptr) {
    XINPUT_BATTERY_INFORMATION battery{};
    if (g_api.getBattery(slot, BATTERY_DEVTYPE_GAMEPAD, &battery) == ERROR_SUCCESS) {
      info.hasBattery = true;
      info.batteryType = battery.BatteryType;
      info.batteryLevel = battery.BatteryLevel;
    }
  } else if (previous.connected) {
    info.hasBattery = previous.hasBattery;
    info.batteryType = previous.batteryType;
    info.batteryLevel = previous.batteryLevel;
  }
  return info;
}

// HID game controllers that are not XInput devices (an XInput device has "IG_" in its
// path). PlayStation and Nintendo pads appear here; when Steam Input or DS4Windows drives
// them, XInput only sees a virtual Xbox controller, and this list says what is behind it.
std::vector<HidPad> ListHidGamepads() {
  std::vector<HidPad> pads;
  GUID hidGuid;
  HidD_GetHidGuid(&hidGuid);
  HDEVINFO set = SetupDiGetClassDevsW(&hidGuid, nullptr, nullptr,
                                      DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
  if (set == INVALID_HANDLE_VALUE) return pads;
  SP_DEVICE_INTERFACE_DATA iface{};
  iface.cbSize = sizeof(iface);
  for (DWORD i = 0; SetupDiEnumDeviceInterfaces(set, nullptr, &hidGuid, i, &iface); ++i) {
    DWORD size = 0;
    SetupDiGetDeviceInterfaceDetailW(set, &iface, nullptr, 0, &size, nullptr);
    if (size == 0) continue;
    std::vector<BYTE> buffer(size);
    auto* detail = reinterpret_cast<SP_DEVICE_INTERFACE_DETAIL_DATA_W*>(buffer.data());
    detail->cbSize = sizeof(SP_DEVICE_INTERFACE_DETAIL_DATA_W);
    if (!SetupDiGetDeviceInterfaceDetailW(set, &iface, detail, size, nullptr, nullptr)) continue;
    std::wstring path = detail->DevicePath;
    if (path.find(L"IG_") != std::wstring::npos || path.find(L"ig_") != std::wstring::npos)
      continue;
    // No access rights: enough for attributes, and works while another app owns the pad.
    HANDLE device = CreateFileW(path.c_str(), 0, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr,
                                OPEN_EXISTING, 0, nullptr);
    if (device == INVALID_HANDLE_VALUE) continue;
    HIDD_ATTRIBUTES attributes{};
    attributes.Size = sizeof(attributes);
    PHIDP_PREPARSED_DATA preparsed = nullptr;
    if (HidD_GetAttributes(device, &attributes) && HidD_GetPreparsedData(device, &preparsed)) {
      HIDP_CAPS caps{};
      bool gamepad = HidP_GetCaps(preparsed, &caps) == HIDP_STATUS_SUCCESS &&
                     caps.UsagePage == 0x01 && (caps.Usage == 0x04 || caps.Usage == 0x05);
      if (gamepad) pads.push_back({attributes.VendorID, attributes.ProductID});
      HidD_FreePreparsedData(preparsed);
    }
    CloseHandle(device);
  }
  SetupDiDestroyDeviceInfoList(set);
  // Stable order: the list is compared against the previous pass to decide whether to notify.
  std::sort(pads.begin(), pads.end(), [](const HidPad& a, const HidPad& b) {
    return a.vendorId != b.vendorId ? a.vendorId < b.vendorId : a.productId < b.productId;
  });
  return pads;
}

Json SlotToJson(int slot, const SlotInfo& info) {
  if (!info.connected) {
    PadSlotDescription bridged;
    if (PadBridge::Instance().DescribeSlot(slot, bridged) && bridged.present) {
      Json battery = nullptr;
      if (bridged.batteryType != 0xFF) {
        battery = Json{{"type", BatteryTypeName(bridged.batteryType)},
                       {"level", BatteryLevelName(bridged.batteryLevel)}};
      }
      Json entry = {
          {"slot", slot},
          {"connected", bridged.connected},
          {"kind", "gamepad"},
          {"wireless", bridged.wireless},
          {"battery", battery},
          {"vendorId", bridged.vendorId},
          {"productId", bridged.productId},
          {"bridged", true},
          {"virtual", bridged.virtualPad},
          {"touchpad", bridged.touchpad},
      };
      if (bridged.virtualPad) {
        entry["name"] = bridged.name;
        entry["ownerPid"] = bridged.ownerPid;
      }
      return entry;
    }
  }
  Json battery = nullptr;
  if (info.connected && info.hasBattery) {
    battery = Json{{"type", BatteryTypeName(info.batteryType)},
                   {"level", BatteryLevelName(info.batteryLevel)}};
  }
  return Json{
      {"slot", slot},
      {"connected", info.connected},
      {"kind", info.connected ? SubTypeName(info.subType) : "unknown"},
      {"wireless", info.connected ? Json(IsWireless(info)) : Json(nullptr)},
      {"battery", battery},
      {"vendorId", info.connected && info.vendorId != 0 ? Json(info.vendorId) : Json(nullptr)},
      {"productId", info.connected && info.vendorId != 0 ? Json(info.productId) : Json(nullptr)},
      {"bridged", false},
      {"virtual", false},
      {"touchpad", false},
  };
}

Json SnapshotLocked() {
  Json list = Json::array();
  for (int slot = 0; slot < XUSER_MAX_COUNT; ++slot) list.push_back(SlotToJson(slot, g_slots[slot]));
  Json pads = Json::array();
  for (const HidPad& pad : g_hidPads) {
    pads.push_back(Json{{"vendorId", pad.vendorId}, {"productId", pad.productId}});
  }
  return Json{{"controllers", list},
              {"hidGamepads", pads},
              {"bridged", PadBridge::Instance().List()}};
}

void EmitTestState(int slot, DWORD& lastPacket, bool& wasConnected) {
  XINPUT_STATE state{};
  GetStateFn read = g_api.getStateEx != nullptr ? g_api.getStateEx : g_api.getState;
  bool connected = read(static_cast<DWORD>(slot), &state) == ERROR_SUCCESS ||
                   PadBridge::Instance().Read(slot, state);
  if (!connected) {
    if (wasConnected) SendEvent("controllerState", Json{{"slot", slot}, {"connected", false}});
    wasConnected = false;
    return;
  }
  if (wasConnected && state.dwPacketNumber == lastPacket) return;  // nothing changed
  wasConnected = true;
  lastPacket = state.dwPacketNumber;
  const XINPUT_GAMEPAD& pad = state.Gamepad;
  Json event = {
      {"slot", slot},
      {"connected", true},
      {"packet", state.dwPacketNumber},
      {"buttons", pad.wButtons & ~kGuideButton},
      {"guide", (pad.wButtons & kGuideButton) != 0},
      {"leftTrigger", pad.bLeftTrigger},
      {"rightTrigger", pad.bRightTrigger},
      {"thumbLX", pad.sThumbLX},
      {"thumbLY", pad.sThumbLY},
      {"thumbRX", pad.sThumbRX},
      {"thumbRY", pad.sThumbRY},
  };
  TouchpadState touchpad;
  if (PadBridge::Instance().ReadTouchpad(slot, touchpad)) {
    event["touchpad"] = Json{
        {"click", touchpad.click},
        {"width", touchpad.width},
        {"height", touchpad.height},
        {"contacts", Json::array({
                         Json{{"id", touchpad.contacts[0].id},
                              {"active", touchpad.contacts[0].active},
                              {"x", touchpad.contacts[0].x},
                              {"y", touchpad.contacts[0].y}},
                         Json{{"id", touchpad.contacts[1].id},
                              {"active", touchpad.contacts[1].active},
                              {"x", touchpad.contacts[1].x},
                              {"y", touchpad.contacts[1].y}},
                     })},
    };
  }
  SendEvent("controllerState", event);
}

// Shortcut: reads every connected slot and fires a fresh tap while LB + RB are held. Runs on
// the monitor thread without the lock (XInputGetState may block briefly).
void PollHotkey(const bool connected[XUSER_MAX_COUNT], const bool enabled[kShortcutCount],
                HotkeyTracker trackers[XUSER_MAX_COUNT][kShortcutCount]) {
  for (int slot = 0; slot < XUSER_MAX_COUNT; ++slot) {
    XINPUT_STATE state{};
    bool read = connected[slot]
                    ? g_api.getState(static_cast<DWORD>(slot), &state) == ERROR_SUCCESS
                    : PadBridge::Instance().Read(slot, state);
    const bool chord = read && (state.Gamepad.wButtons & kShortcutChord) == kShortcutChord;
    for (size_t i = 0; i < kShortcutCount; ++i) {
      HotkeyTracker& tracker = trackers[slot][i];
      if (!enabled[i]) {
        tracker = HotkeyTracker{};
        continue;
      }
      const bool tap = read && (state.Gamepad.wButtons & kShortcuts[i].tap) != 0;
      const bool fired = chord && tracker.chordHeld && tap && !tracker.tapHeld;
      tracker.chordHeld = chord;
      tracker.tapHeld = tap;
      if (fired) SendEvent(kShortcuts[i].event, Json{{"slot", slot}});
    }
  }
}

void Run() {
  using Clock = std::chrono::steady_clock;
  auto nextPresenceCheck = Clock::now();
  auto nextBatteryCheck = Clock::now();
  int streamedSlot = -1;
  DWORD lastPacket = 0;
  bool wasConnected = false;
  bool hidListed = false;
  HotkeyTracker trackers[XUSER_MAX_COUNT][kShortcutCount];

  std::unique_lock<std::mutex> lock(g_mutex);
  while (g_running) {
    auto now = Clock::now();
    if (g_refreshRequested.exchange(false)) nextPresenceCheck = now;

    // Presence: once per second while a pad is connected, every three seconds while none
    // is. Polling an empty slot is slow (it probes the driver), so it never runs at
    // test-stream frequency. RPC callers (List) wake it early for a fresh snapshot.
    if (now >= nextPresenceCheck) {
      bool withBattery = now >= nextBatteryCheck;
      bool changed = false;
      SlotInfo fresh[XUSER_MAX_COUNT];
      SlotInfo previous[XUSER_MAX_COUNT];
      for (int slot = 0; slot < XUSER_MAX_COUNT; ++slot) previous[slot] = g_slots[slot];
      lock.unlock();
      for (int slot = 0; slot < XUSER_MAX_COUNT; ++slot) {
        fresh[slot] = ReadSlot(static_cast<DWORD>(slot), withBattery, previous[slot]);
      }
      bool replugged = !hidListed;
      for (int slot = 0; slot < XUSER_MAX_COUNT; ++slot) {
        if (fresh[slot].connected != previous[slot].connected ||
            fresh[slot].vendorId != previous[slot].vendorId) {
          replugged = true;
        }
      }
      // HID enumeration is slower than XInput, so it runs when a slot changes owner (a
      // translator creates its virtual slot when the physical pad connects) and on the
      // 15-second battery pass, which catches pads no XInput/translator layer reports.
      const bool refreshHid = replugged || withBattery;
      std::vector<HidPad> pads;
      if (refreshHid) pads = ListHidGamepads();
      lock.lock();
      for (int slot = 0; slot < XUSER_MAX_COUNT; ++slot) {
        if (fresh[slot] != g_slots[slot]) changed = true;
        g_slots[slot] = fresh[slot];
      }
      if (refreshHid) {
        hidListed = true;
        if (g_hidPads != pads) {
          g_hidPads = std::move(pads);
          changed = true;
        }
      }
      g_anyPad = AnyPadLocked();
      if (changed) SendEvent("controllersChanged", SnapshotLocked());
      nextPresenceCheck = now + (g_anyPad ? kPresenceActiveInterval : kPresenceIdleInterval);
      if (withBattery) nextBatteryCheck = now + std::chrono::seconds(15);
      ++g_presenceEpoch;
      g_presenceDone.notify_all();
    }

    // Test stream for the Controllers page: ~60 Hz, only while requested.
    if (g_testSlot != streamedSlot) {
      streamedSlot = g_testSlot;
      wasConnected = false;
    }
    if (streamedSlot >= 0) {
      int slot = streamedSlot;
      lock.unlock();
      EmitTestState(slot, lastPacket, wasConnected);
      lock.lock();
    }

    // Shortcut polling runs at test-stream rate only while a pad is connected; with no
    // pad there is nothing to read, so the loop sleeps until the next presence check.
    const bool shortcuts = AnyShortcutEnabled();
    const bool pollShortcuts = shortcuts && g_anyPad;
    if (pollShortcuts) {
      bool connected[XUSER_MAX_COUNT];
      bool enabled[kShortcutCount];
      for (int slot = 0; slot < XUSER_MAX_COUNT; ++slot) connected[slot] = g_slots[slot].connected;
      for (size_t i = 0; i < kShortcutCount; ++i) enabled[i] = g_shortcutEnabled[i];
      lock.unlock();
      PollHotkey(connected, enabled, trackers);
      lock.lock();
    } else {
      for (auto& slotTrackers : trackers) {
        for (HotkeyTracker& tracker : slotTrackers) tracker = HotkeyTracker{};
      }
    }

    if (streamedSlot >= 0) {
      g_wake.wait_for(lock, std::chrono::milliseconds(16));
    } else if (pollShortcuts) {
      g_wake.wait_until(lock, (std::min)(nextPresenceCheck, Clock::now() + kHotkeyPollMs));
    } else {
      g_wake.wait_until(lock, nextPresenceCheck);
    }
  }
}

}  // namespace

ControllerMonitor& ControllerMonitor::Instance() {
  static ControllerMonitor instance;
  return instance;
}

bool ControllerMonitor::Start() {
  HMODULE module = LoadLibraryW(L"xinput1_4.dll");
  if (module == nullptr) module = LoadLibraryW(L"xinput9_1_0.dll");
  if (module == nullptr) return false;
  g_api.getState = reinterpret_cast<GetStateFn>(GetProcAddress(module, "XInputGetState"));
  g_api.getStateEx = reinterpret_cast<GetStateFn>(GetProcAddress(module, MAKEINTRESOURCEA(100)));
  g_api.getCapabilities =
      reinterpret_cast<GetCapabilitiesFn>(GetProcAddress(module, "XInputGetCapabilities"));
  g_api.getCapabilitiesEx =
      reinterpret_cast<GetCapabilitiesExFn>(GetProcAddress(module, MAKEINTRESOURCEA(108)));
  g_api.getBattery =
      reinterpret_cast<GetBatteryFn>(GetProcAddress(module, "XInputGetBatteryInformation"));
  g_api.setState = reinterpret_cast<SetStateFn>(GetProcAddress(module, "XInputSetState"));
  if (g_api.getState == nullptr || g_api.getCapabilities == nullptr) return false;

  std::lock_guard<std::mutex> lock(g_mutex);
  if (g_running) return true;
  g_running = true;
  g_thread = std::thread(Run);
  return true;
}

void ControllerMonitor::Stop() {
  {
    std::lock_guard<std::mutex> lock(g_mutex);
    if (!g_running) return;
    g_running = false;
  }
  g_wake.notify_all();
  if (g_thread.joinable()) g_thread.join();
}

Json ControllerMonitor::List() {
  uint64_t target = 0;
  {
    std::lock_guard<std::mutex> lock(g_mutex);
    if (!g_running) return Json{{"controllers", Json::array()}};
    target = g_presenceEpoch + 1;
    g_refreshRequested.store(true);
  }
  g_wake.notify_all();
  std::unique_lock<std::mutex> lock(g_mutex);
  if (!g_running) return Json{{"controllers", Json::array()}};
  // Wait for the monitor thread to finish a pass that started after this request, so the
  // snapshot never carries the previous (possibly disconnected) slot state.
  g_presenceDone.wait_for(lock, std::chrono::seconds(3),
                          [target] { return !g_running || g_presenceEpoch >= target; });
  if (!g_running) return Json{{"controllers", Json::array()}};
  return SnapshotLocked();
}

void ControllerMonitor::StartTest(int slot) {
  {
    std::lock_guard<std::mutex> lock(g_mutex);
    g_testSlot = (slot >= 0 && slot < XUSER_MAX_COUNT) ? slot : -1;
  }
  g_wake.notify_all();
}

bool ControllerMonitor::SlotConnected(int slot) {
  std::lock_guard<std::mutex> lock(g_mutex);
  return slot >= 0 && slot < XUSER_MAX_COUNT && g_slots[slot].connected;
}

void ControllerMonitor::MarkChanged() {
  {
    std::lock_guard<std::mutex> lock(g_mutex);
    g_anyPad = AnyPadLocked();
    g_refreshRequested.store(true);
    SendEvent("controllersChanged", SnapshotLocked());
  }
  g_wake.notify_all();
}

void ControllerMonitor::MeasurePollingRate(int slot) {
  static std::atomic<bool> busy{false};
  if (slot < 0 || slot >= XUSER_MAX_COUNT || g_api.getState == nullptr || busy.exchange(true)) {
    return;
  }
  std::thread([slot] {
    // XInput's packet number changes with every report that differs from the previous one,
    // so while a stick moves it counts the controller's reports. Polled far faster than any
    // controller reports (up to 1000 Hz), yielding the core between reads.
    LARGE_INTEGER frequency{}, start{}, now{};
    QueryPerformanceFrequency(&frequency);
    QueryPerformanceCounter(&start);
    const LONGLONG duration = frequency.QuadPart * 2;
    DWORD lastPacket = 0;
    bool first = true;
    bool connected = true;
    int64_t changes = 0;
    do {
      XINPUT_STATE state{};
      bool readable = g_api.getState != nullptr &&
                      g_api.getState(static_cast<DWORD>(slot), &state) == ERROR_SUCCESS;
      if (!readable) readable = PadBridge::Instance().Read(slot, state);
      if (!readable) {
        connected = false;
        break;
      }
      if (!first && state.dwPacketNumber != lastPacket) ++changes;
      lastPacket = state.dwPacketNumber;
      first = false;
      SwitchToThread();
      QueryPerformanceCounter(&now);
    } while (now.QuadPart - start.QuadPart < duration);
    const double seconds = static_cast<double>(now.QuadPart - start.QuadPart) /
                           static_cast<double>(frequency.QuadPart);
    Json rate = nullptr;
    if (connected && seconds > 0) rate = static_cast<int>(changes / seconds + 0.5);
    SendEvent("pollingRate", Json{{"slot", slot}, {"updatesPerSecond", rate}});
    busy = false;
  }).detach();
}

void ControllerMonitor::StopTest() {
  {
    std::lock_guard<std::mutex> lock(g_mutex);
    g_testSlot = -1;
  }
  g_wake.notify_all();
}

void ControllerMonitor::SetHotkeyEnabled(bool enabled) {
  {
    std::lock_guard<std::mutex> lock(g_mutex);
    g_shortcutEnabled[0] = enabled;
  }
  g_wake.notify_all();
}

void ControllerMonitor::SetOverlayHotkeyEnabled(bool enabled) {
  {
    std::lock_guard<std::mutex> lock(g_mutex);
    g_shortcutEnabled[1] = enabled;
  }
  g_wake.notify_all();
}

bool ControllerMonitor::Rumble(int slot, const std::string& pattern) {
  if (g_api.setState == nullptr || slot < 0 || slot >= XUSER_MAX_COUNT) return false;
  int pulses = pattern == "on" ? 1 : pattern == "off" ? 2 : 3;
  auto pulseLength = std::chrono::milliseconds(pattern == "on" ? 350 : 140);
  // A newer pattern on any slot ends the previous one early.
  unsigned generation = ++g_rumbleGeneration;
  std::thread([slot, pulses, pulseLength, generation] {
    auto send = [slot](XINPUT_VIBRATION& vibration) {
      if (g_api.setState != nullptr &&
          g_api.setState(static_cast<DWORD>(slot), &vibration) == ERROR_SUCCESS) {
        return;
      }
      PadBridge::Instance().Rumble(slot, vibration.wLeftMotorSpeed, vibration.wRightMotorSpeed);
    };
    for (int i = 0; i < pulses && g_rumbleGeneration == generation; ++i) {
      XINPUT_VIBRATION on{40000, 40000};
      send(on);
      std::this_thread::sleep_for(pulseLength);
      XINPUT_VIBRATION off{0, 0};
      send(off);
      if (i + 1 < pulses) std::this_thread::sleep_for(std::chrono::milliseconds(120));
    }
  }).detach();
  return true;
}

}  // namespace inputsplit::helper
