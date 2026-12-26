// xinput_bridge.cpp — keep the game reading its controller while it is in the background,
// and bind the game's "player 1" to the controller chosen in InputSplit.
//
// What it does:
//  * Pre-loads every XInput DLL variant and hooks each one. Games may load XInput later;
//    they then receive the module we already hooked. (Technique from ProtoInput
//    XinputHook.cpp, where a comment notes Terraria loads XInput late.)
//  * Hooks the hidden XInputGetStateEx (ordinal 100) used by some games to read the
//    Guide button (also from ProtoInput).
//  * Slot lock: the game's user index 0 is redirected to the chosen physical slot and
//    indexes 1..3 report "not connected", so the game sees exactly one controller.
//    (User-index remapping from ProtoInput.) Every connected controller is merged into
//    that single player, so a second pad or an agent's virtual pad still plays.
//    Vibration goes to all of them.
//  * Background: XInputEnable(FALSE) — which games call when they lose focus to make
//    XInput return neutral data — is ignored while isolation is active. (InputSplit's own;
//    ProtoInput does not hook XInputEnable.)
//  * Counts XInputGetState calls, so the UI can prove the game is really reading the pad.
//
// All variants talk to the same driver, so every detour forwards to the trampolines of a
// single "canonical" module (xinput1_4 on Windows 10/11).
#include "modules.h"

#include <xinput.h>

#include <mutex>
#include <string>

#include "../common/hold_repeat.h"
#include "../common/xinput_merge.h"
#include "hook_state.h"
#include "minhook_util.h"

namespace inputsplit::hook {
namespace {

namespace pad = inputsplit::pad;

using GetStateFn = DWORD(WINAPI*)(DWORD, XINPUT_STATE*);
using SetStateFn = DWORD(WINAPI*)(DWORD, XINPUT_VIBRATION*);
using GetCapabilitiesFn = DWORD(WINAPI*)(DWORD, DWORD, XINPUT_CAPABILITIES*);
using EnableFn = void(WINAPI*)(BOOL);
using GetBatteryFn = DWORD(WINAPI*)(DWORD, BYTE, XINPUT_BATTERY_INFORMATION*);
using GetKeystrokeFn = DWORD(WINAPI*)(DWORD, DWORD, XINPUT_KEYSTROKE*);

constexpr DWORD kUserIndexAny = 0x000000FF;  // XUSER_INDEX_ANY
const LPCSTR kGetStateExOrdinal = MAKEINTRESOURCEA(100);  // export by ordinal

// Trampolines of the canonical module. Detours of every variant forward here.
struct Canonical {
  GetStateFn getState = nullptr;
  GetStateFn getStateEx = nullptr;
  SetStateFn setState = nullptr;
  GetCapabilitiesFn getCapabilities = nullptr;
  EnableFn enable = nullptr;
  GetBatteryFn getBattery = nullptr;
  GetKeystrokeFn getKeystroke = nullptr;
} g_real;

std::atomic<bool> g_gameWantsEnabled{true};  // last value the game passed to XInputEnable

// ---- Pad bridge: PlayStation / Nintendo controllers the helper shows as XInput slots ----
// The helper owns a named section and refreshes its header heartbeat while it is alive. A
// cached view is revalidated on every access; a stale view (helper stopped, crashed or was
// restarted) is unmapped and the section is reopened with a short retry interval.
constexpr ULONGLONG kBridgeStaleMs = proto::kPadBridgeStaleMs;
constexpr ULONGLONG kBridgeRetryMs = 750;

std::mutex g_bridgeMutex;
proto::PadBridgeMemory* g_bridge = nullptr;
ULONGLONG g_bridgeNextTry = 0;

bool HeartbeatFresh(uint64_t heartbeat, uint64_t now) {
  return heartbeat != 0 && now >= heartbeat && now - heartbeat <= kBridgeStaleMs;
}

bool HeaderValid(const proto::PadBridgeMemory* memory, uint64_t now) {
  return memory != nullptr && memory->magic == proto::kPadBridgeMagic &&
         memory->version == proto::kProtocolVersion && memory->ownerPid != 0 &&
         HeartbeatFresh(memory->heartbeat, now);
}

void UnmapBridgeLocked() {
  if (g_bridge != nullptr) {
    UnmapViewOfFile(g_bridge);
    g_bridge = nullptr;
  }
}

proto::PadBridgeMemory* AcquireBridgeLocked() {
  const ULONGLONG now = GetTickCount64();
  if (g_bridge != nullptr) {
    if (HeaderValid(g_bridge, now)) return g_bridge;
    Log(LogLevel::Info, "Pad bridge disconnected");
    UnmapBridgeLocked();
    g_bridgeNextTry = now + kBridgeRetryMs;
  }
  if (now < g_bridgeNextTry) return nullptr;
  // Not there yet: the helper may turn the bridge on later.
  HANDLE section =
      OpenFileMappingW(FILE_MAP_READ | FILE_MAP_WRITE, FALSE, proto::kPadBridgeName);
  if (section == nullptr) {
    g_bridgeNextTry = now + kBridgeRetryMs;
    return nullptr;
  }
  void* view = MapViewOfFile(section, FILE_MAP_READ | FILE_MAP_WRITE, 0, 0,
                             sizeof(proto::PadBridgeMemory));
  CloseHandle(section);  // the view keeps the section alive
  if (view == nullptr) {
    g_bridgeNextTry = now + kBridgeRetryMs;
    return nullptr;
  }
  auto* memory = static_cast<proto::PadBridgeMemory*>(view);
  if (!HeaderValid(memory, now)) {
    UnmapViewOfFile(view);
    g_bridgeNextTry = now + kBridgeRetryMs;
    return nullptr;
  }
  g_bridge = memory;
  Log(LogLevel::Info, "Pad bridge connected");
  return memory;
}

// Only while InputSplit isolates this game; a stopped session leaves the game as it was.
// Caller holds g_bridgeMutex.
proto::BridgedPad* BridgedEntryLocked(DWORD physical) {
  if (physical >= proto::kControllerSlots || g_active.load(std::memory_order_relaxed) == 0) return nullptr;
  proto::PadBridgeMemory* bridge = AcquireBridgeLocked();
  if (bridge == nullptr || bridge->slots[physical].connected == 0) return nullptr;
  return &bridge->slots[physical];
}

bool ReadBridged(DWORD physical, XINPUT_STATE* state) {
  if (state == nullptr) return false;
  std::lock_guard<std::mutex> lock(g_bridgeMutex);
  proto::BridgedPad* pad = BridgedEntryLocked(physical);
  if (pad == nullptr) return false;
  for (int attempt = 0; attempt < 4; ++attempt) {
    const uint32_t before = *reinterpret_cast<volatile uint32_t*>(&pad->sequence);
    if (before & 1) continue;  // the helper is writing
    MemoryBarrier();
    XINPUT_STATE copy{};
    copy.dwPacketNumber = pad->packet;
    copy.Gamepad.wButtons = pad->buttons;
    copy.Gamepad.bLeftTrigger = pad->leftTrigger;
    copy.Gamepad.bRightTrigger = pad->rightTrigger;
    copy.Gamepad.sThumbLX = pad->thumbLX;
    copy.Gamepad.sThumbLY = pad->thumbLY;
    copy.Gamepad.sThumbRX = pad->thumbRX;
    copy.Gamepad.sThumbRY = pad->thumbRY;
    MemoryBarrier();
    if (*reinterpret_cast<volatile uint32_t*>(&pad->sequence) == before) {
      *state = copy;
      return true;
    }
  }
  return false;
}

// ---- Every controller drives player 1 while the slot lock is on -----------------------
// The slot lock makes the game only read XInput user 0 and expect one controller. Other
// connected controllers (a second physical pad, a bridged PlayStation pad, an agent's
// virtual pad) are merged into that player instead of ignored: buttons OR together,
// triggers take the stronger value, and each stick follows whichever controller deflects
// it further. The chosen slot is merged first, so it wins exact ties.
constexpr WORD kGuideButtonBit = 0x0400;

std::mutex g_mergedMutex;
XINPUT_GAMEPAD g_mergedPad{};
uint32_t g_mergedPacket = 0;

uint32_t MergedPacketNumber(const XINPUT_GAMEPAD& pad) {
  std::lock_guard<std::mutex> lock(g_mergedMutex);
  if (!pad::SameGamepad(pad, g_mergedPad)) {
    g_mergedPad = pad;
    ++g_mergedPacket;
  }
  return g_mergedPacket;
}

bool ReadSlotState(DWORD slot, bool extended, XINPUT_STATE* state) {
  if (state == nullptr || slot >= proto::kControllerSlots) return false;
  GetStateFn real = extended && g_real.getStateEx != nullptr ? g_real.getStateEx : g_real.getState;
  if (real != nullptr && real(slot, state) == ERROR_SUCCESS) return true;
  return ReadBridged(slot, state);
}

bool ReadMergedPlayerOne(DWORD primary, bool extended, XINPUT_STATE* state) {
  if (state == nullptr) return false;
  XINPUT_GAMEPAD merged{};
  bool any = false;
  auto include = [&](DWORD slot) {
    XINPUT_STATE source{};
    if (!ReadSlotState(slot, extended, &source)) return;
    pad::MergeGamepad(source.Gamepad, merged);
    any = true;
  };
  if (primary < proto::kControllerSlots) include(primary);
  for (DWORD slot = 0; slot < proto::kControllerSlots; ++slot) {
    if (slot != primary) include(slot);
  }
  if (!any) return false;
  state->dwPacketNumber = MergedPacketNumber(merged);
  state->Gamepad = merged;
  return true;
}

// ---- D-pad hold repeat ----------------------------------------------------------------
// The repeat and hold-marker state machines live in hold_repeat.h so host tests can
// exercise their exact timing. Only the four D-pad bits and LB are touched here.

std::mutex g_repeatMutex;
pad::DpadRepeatBit g_repeat[proto::kControllerSlots][4];      // [physical slot][D-pad bit]
pad::ShoulderHoldMarker g_shoulder[proto::kControllerSlots];  // [physical slot]

// The Treyarch Zombies GSC scripts need D-pad hold repeat and the LB hold marker. The
// process list defaults to t6zm.exe; set INPUTSPLIT_HOLD_REPEAT_PROCESS to a semicolon-
// separated list of exe names (or "*" for every game) to enable it elsewhere.
bool HoldRepeatEnabledForProcess() {
  static const bool result = [] {
    wchar_t path[MAX_PATH * 2] = {};
    const DWORD length = GetModuleFileNameW(nullptr, path, static_cast<DWORD>(sizeof(path) / sizeof(path[0])));
    if (length == 0 || length >= sizeof(path) / sizeof(path[0])) return false;
    const wchar_t* name = path;
    for (const wchar_t* p = path; *p != L'\0'; ++p) {
      if (*p == L'\\' || *p == L'/') name = p + 1;
    }
    wchar_t overrideList[512] = {};
    const DWORD overrideLength = GetEnvironmentVariableW(L"INPUTSPLIT_HOLD_REPEAT_PROCESS", overrideList, 512);
    if (overrideLength > 0 && overrideLength < 512) {
      std::wstring list(overrideList, overrideLength);
      size_t start = 0;
      while (start <= list.size()) {
        const size_t end = list.find_first_of(L";,", start);
        std::wstring token = list.substr(start, end == std::wstring::npos ? std::wstring::npos : end - start);
        while (!token.empty() && token.front() == L' ') token.erase(token.begin());
        while (!token.empty() && token.back() == L' ') token.pop_back();
        if (token == L"*" || (!token.empty() && _wcsicmp(token.c_str(), name) == 0)) return true;
        if (end == std::wstring::npos) break;
        start = end + 1;
      }
      return false;
    }
    return _wcsicmp(name, L"t6zm.exe") == 0;
  }();
  return result;
}

void ApplyHoldRepeat(DWORD physical, XINPUT_STATE* state) {
  if (state == nullptr || physical >= proto::kControllerSlots) return;
  if (g_active.load(std::memory_order_relaxed) == 0 || !HoldRepeatEnabledForProcess()) return;
  const uint64_t now = GetTickCount64();
  std::lock_guard<std::mutex> lock(g_repeatMutex);
  uint16_t buttons = static_cast<uint16_t>(state->Gamepad.wButtons);
  buttons = pad::StepDpadRepeat(g_repeat[physical], buttons, now);
  buttons = pad::StepShoulderHoldMarker(g_shoulder[physical], buttons, now);
  state->Gamepad.wButtons = buttons;
}

bool WriteBridgedRumble(DWORD physical, const XINPUT_VIBRATION* vibration) {
  if (vibration == nullptr) return false;
  std::lock_guard<std::mutex> lock(g_bridgeMutex);
  proto::BridgedPad* pad = BridgedEntryLocked(physical);
  if (pad == nullptr) return false;
  pad->rumbleLeft = vibration->wLeftMotorSpeed;
  pad->rumbleRight = vibration->wRightMotorSpeed;
  MemoryBarrier();
  InterlockedIncrement(reinterpret_cast<volatile LONG*>(&pad->rumbleSequence));
  return true;
}

DWORD WriteMergedRumble(XINPUT_VIBRATION* vibration) {
  if (vibration == nullptr) return ERROR_BAD_ARGUMENTS;
  bool any = false;
  for (DWORD slot = 0; slot < proto::kControllerSlots; ++slot) {
    if (g_real.setState != nullptr && g_real.setState(slot, vibration) == ERROR_SUCCESS) {
      any = true;
    } else if (WriteBridgedRumble(slot, vibration)) {
      any = true;
    }
  }
  return any ? ERROR_SUCCESS : ERROR_DEVICE_NOT_CONNECTED;
}

bool ReadBridgedCapabilities(DWORD physical, XINPUT_CAPABILITIES* caps) {
  if (caps == nullptr) return false;
  std::lock_guard<std::mutex> lock(g_bridgeMutex);
  proto::BridgedPad* pad = BridgedEntryLocked(physical);
  if (pad == nullptr) return false;
  // A wired Xbox gamepad with every button, both sticks and both motors.
  *caps = XINPUT_CAPABILITIES{};
  caps->Type = XINPUT_DEVTYPE_GAMEPAD;
  caps->SubType = XINPUT_DEVSUBTYPE_GAMEPAD;
  caps->Flags = pad->wireless != 0 ? XINPUT_CAPS_WIRELESS : 0;
  caps->Gamepad.wButtons = 0xF3FF;
  caps->Gamepad.bLeftTrigger = 0xFF;
  caps->Gamepad.bRightTrigger = 0xFF;
  caps->Gamepad.sThumbLX = static_cast<SHORT>(0xFFC0);
  caps->Gamepad.sThumbLY = static_cast<SHORT>(0xFFC0);
  caps->Gamepad.sThumbRX = static_cast<SHORT>(0xFFC0);
  caps->Gamepad.sThumbRY = static_cast<SHORT>(0xFFC0);
  caps->Vibration.wLeftMotorSpeed = 0xFFFF;
  caps->Vibration.wRightMotorSpeed = 0xFFFF;
  return true;
}

bool ReadBridgedBattery(DWORD physical, XINPUT_BATTERY_INFORMATION* info) {
  if (info == nullptr) return false;
  std::lock_guard<std::mutex> lock(g_bridgeMutex);
  proto::BridgedPad* pad = BridgedEntryLocked(physical);
  if (pad == nullptr) return false;
  info->BatteryType = pad->batteryType;
  info->BatteryLevel = pad->batteryLevel;
  return true;
}

// Maps the game's user index to a physical slot. Returns false if the game should see
// "no controller" for this index.
bool MapUserIndex(DWORD userIndex, DWORD& physical) {
  if (!IsActive(proto::kFeatureXInputSlotLock)) {
    if (!PlayerOrderSlot(userIndex, physical)) physical = userIndex;
    return true;
  }
  DWORD slot = g_xinputSlot.load(std::memory_order_relaxed);
  if (slot >= proto::kControllerSlots) return false;
  if (userIndex == 0 || userIndex == kUserIndexAny) {
    physical = slot;
    return true;
  }
  return false;
}

DWORD WINAPI DetourGetState(DWORD userIndex, XINPUT_STATE* state) {
  Count(g_counters.xinputReads);
  DWORD physical = 0;
  if (!MapUserIndex(userIndex, physical)) return ERROR_DEVICE_NOT_CONNECTED;
  if (IsActive(proto::kFeatureXInputSlotLock)) {
    XINPUT_STATE merged{};
    if (!ReadMergedPlayerOne(physical, false, &merged)) return ERROR_DEVICE_NOT_CONNECTED;
    merged.Gamepad.wButtons &= static_cast<WORD>(~kGuideButtonBit);  // Guide: GetStateEx only
    ApplyTuning(&merged);
    ApplyHoldRepeat(physical, &merged);
    OnControllerRead(physical, &merged);
    if (state != nullptr) *state = merged;
    return ERROR_SUCCESS;
  }
  DWORD result = g_real.getState(physical, state);
  if (result != ERROR_SUCCESS && ReadBridged(physical, state)) {
    result = ERROR_SUCCESS;
    if (state != nullptr) state->Gamepad.wButtons &= static_cast<WORD>(~kGuideButtonBit);
  }
  if (result == ERROR_SUCCESS) {
    ApplyTuning(state);
    ApplyHoldRepeat(physical, state);
    OnControllerRead(physical, state);
  }
  return result;
}

DWORD WINAPI DetourGetStateEx(DWORD userIndex, XINPUT_STATE* state) {
  Count(g_counters.xinputReads);
  DWORD physical = 0;
  if (!MapUserIndex(userIndex, physical)) return ERROR_DEVICE_NOT_CONNECTED;
  if (IsActive(proto::kFeatureXInputSlotLock)) {
    XINPUT_STATE merged{};
    if (!ReadMergedPlayerOne(physical, true, &merged)) return ERROR_DEVICE_NOT_CONNECTED;
    ApplyTuning(&merged);
    ApplyHoldRepeat(physical, &merged);
    OnControllerRead(physical, &merged);
    if (state != nullptr) *state = merged;
    return ERROR_SUCCESS;
  }
  GetStateFn fn = g_real.getStateEx != nullptr ? g_real.getStateEx : g_real.getState;
  DWORD result = fn(physical, state);
  if (result != ERROR_SUCCESS && ReadBridged(physical, state)) result = ERROR_SUCCESS;
  if (result == ERROR_SUCCESS) {
    ApplyTuning(state);
    ApplyHoldRepeat(physical, state);
    OnControllerRead(physical, state);
  }
  return result;
}

DWORD WINAPI DetourSetState(DWORD userIndex, XINPUT_VIBRATION* vibration) {
  DWORD physical = 0;
  if (!MapUserIndex(userIndex, physical)) return ERROR_DEVICE_NOT_CONNECTED;
  if (IsActive(proto::kFeatureXInputSlotLock)) return WriteMergedRumble(vibration);
  DWORD result = g_real.setState(physical, vibration);
  if (result != ERROR_SUCCESS && WriteBridgedRumble(physical, vibration)) {
    result = ERROR_SUCCESS;
  }
  return result;
}

DWORD WINAPI DetourGetCapabilities(DWORD userIndex, DWORD flags, XINPUT_CAPABILITIES* caps) {
  DWORD physical = 0;
  if (!MapUserIndex(userIndex, physical)) return ERROR_DEVICE_NOT_CONNECTED;
  auto read = [&](DWORD slot) {
    DWORD result = g_real.getCapabilities(slot, flags, caps);
    if (result != ERROR_SUCCESS && ReadBridgedCapabilities(slot, caps)) {
      result = ERROR_SUCCESS;
    }
    return result;
  };
  DWORD result = read(physical);
  if (result != ERROR_SUCCESS && IsActive(proto::kFeatureXInputSlotLock)) {
    for (DWORD slot = 0; slot < proto::kControllerSlots && result != ERROR_SUCCESS; ++slot) {
      if (slot != physical) result = read(slot);
    }
  }
  return result;
}

DWORD WINAPI DetourGetBattery(DWORD userIndex, BYTE devType, XINPUT_BATTERY_INFORMATION* info) {
  DWORD physical = 0;
  if (!MapUserIndex(userIndex, physical)) return ERROR_DEVICE_NOT_CONNECTED;
  auto read = [&](DWORD slot) {
    DWORD result = g_real.getBattery != nullptr ? g_real.getBattery(slot, devType, info)
                                                : ERROR_DEVICE_NOT_CONNECTED;
    if (result != ERROR_SUCCESS && ReadBridgedBattery(slot, info)) result = ERROR_SUCCESS;
    return result;
  };
  DWORD result = read(physical);
  if (result != ERROR_SUCCESS && IsActive(proto::kFeatureXInputSlotLock)) {
    for (DWORD slot = 0; slot < proto::kControllerSlots && result != ERROR_SUCCESS; ++slot) {
      if (slot != physical) result = read(slot);
    }
  }
  return result;
}

DWORD WINAPI DetourGetKeystroke(DWORD userIndex, DWORD reserved, XINPUT_KEYSTROKE* keystroke) {
  DWORD physical = 0;
  if (!MapUserIndex(userIndex, physical)) return ERROR_DEVICE_NOT_CONNECTED;
  if (g_real.getKeystroke == nullptr) return ERROR_EMPTY;
  DWORD result = g_real.getKeystroke(physical, reserved, keystroke);
  // Report the index the game asked for, not the physical slot.
  if (result == ERROR_SUCCESS && keystroke != nullptr && userIndex != kUserIndexAny &&
      physical != userIndex) {
    keystroke->UserIndex = static_cast<BYTE>(userIndex);
  }
  return result;
}

void WINAPI DetourEnable(BOOL enable) {
  g_gameWantsEnabled.store(enable != FALSE, std::memory_order_relaxed);
  if (!enable && IsActive(proto::kFeatureXInputBackground)) {
    Count(g_counters.xinputEnableBlocked);
    return;  // keep XInput delivering real data while the game is in the background
  }
  if (g_real.enable != nullptr) g_real.enable(enable);
}

// Hooks one XInput module. Trampolines are stored only for the canonical module.
bool HookModule(const wchar_t* name, bool canonical) {
  HMODULE module = GetModuleHandleW(name);
  if (module == nullptr) return false;

  Canonical discarded;  // trampolines of non-canonical variants are not needed
  Canonical& out = canonical ? g_real : discarded;

  bool ok = CreateHookAt(GetProcAddress(module, "XInputGetState"), &DetourGetState,
                         &out.getState, "XInputGetState");
  ok = CreateHookAt(GetProcAddress(module, "XInputSetState"), &DetourSetState, &out.setState,
                    "XInputSetState") && ok;
  ok = CreateHookAt(GetProcAddress(module, "XInputGetCapabilities"), &DetourGetCapabilities,
                    &out.getCapabilities, "XInputGetCapabilities") && ok;

  // Optional exports: not every variant has them, so missing ones are not failures.
  if (FARPROC p = GetProcAddress(module, "XInputEnable")) {
    CreateHookAt(p, &DetourEnable, &out.enable, "XInputEnable");
  }
  if (FARPROC p = GetProcAddress(module, "XInputGetBatteryInformation")) {
    CreateHookAt(p, &DetourGetBattery, &out.getBattery, "XInputGetBatteryInformation");
  }
  if (FARPROC p = GetProcAddress(module, "XInputGetKeystroke")) {
    CreateHookAt(p, &DetourGetKeystroke, &out.getKeystroke, "XInputGetKeystroke");
  }
  if (FARPROC p = GetProcAddress(module, kGetStateExOrdinal)) {
    CreateHookAt(p, &DetourGetStateEx, &out.getStateEx, "XInputGetStateEx(#100)");
  }
  Log(LogLevel::Info, "Hooked %ls%s", name, canonical ? " (canonical)" : "");
  return ok;
}

}  // namespace

bool InstallXInputHooks() {
  // Called from the pipe worker (Configure) and lazily from the key-emulation thread.
  std::lock_guard<std::recursive_mutex> installGuard(HookInstallMutex());
  static bool installed = false;
  if (installed) return true;
  if (!EnsureMinHook()) {
    Log(LogLevel::Error, "Could not initialise MinHook for XInput");
    return false;
  }

  // Preferred first: the first variant that loads becomes canonical.
  const wchar_t* variants[] = {L"xinput1_4.dll", L"xinput1_3.dll", L"xinput9_1_0.dll",
                               L"xinput1_2.dll", L"xinput1_1.dll"};
  bool haveCanonical = false;
  for (const wchar_t* name : variants) {
    // LoadLibrary keeps the module loaded for the life of the process, so the game's own
    // later LoadLibrary receives this already-hooked copy.
    if (LoadLibraryW(name) == nullptr) continue;
    bool ok = HookModule(name, !haveCanonical);
    if (!haveCanonical) {
      if (!ok || g_real.getState == nullptr || g_real.setState == nullptr ||
          g_real.getCapabilities == nullptr) {
        Log(LogLevel::Error, "Could not hook the canonical XInput module %ls", name);
        return false;
      }
      haveCanonical = true;
    }
  }
  if (!haveCanonical) {
    Log(LogLevel::Error, "No XInput DLL could be loaded");
    return false;
  }
  installed = ApplyQueuedHooks();
  return installed;
}

bool ReadPlayerOnePad(XINPUT_STATE* state) {
  if (state == nullptr) return false;
  {
    std::lock_guard<std::recursive_mutex> installGuard(HookInstallMutex());
    if (g_real.getState == nullptr && !InstallXInputHooks()) return false;
  }
  DWORD physical = 0;
  if (!MapUserIndex(0, physical)) return false;
  if (IsActive(proto::kFeatureXInputSlotLock)) {
    XINPUT_STATE merged{};
    if (!ReadMergedPlayerOne(physical, false, &merged)) return false;
    merged.Gamepad.wButtons &= static_cast<WORD>(~kGuideButtonBit);
    ApplyTuning(&merged);
    *state = merged;
    return true;
  }
  if (g_real.getState(physical, state) != ERROR_SUCCESS && !ReadBridged(physical, state)) {
    return false;
  }
  ApplyTuning(state);
  return true;
}

void ResetPadBridge() {
  {
    std::lock_guard<std::mutex> lock(g_mergedMutex);
    g_mergedPad = XINPUT_GAMEPAD{};
    g_mergedPacket = 0;
  }
  {
    std::lock_guard<std::mutex> lock(g_repeatMutex);
    for (auto& bits : g_repeat) pad::ResetDpadRepeat(bits);
    for (pad::ShoulderHoldMarker& sh : g_shoulder) sh = pad::ShoulderHoldMarker{};
  }
  std::lock_guard<std::mutex> lock(g_bridgeMutex);
  if (g_bridge != nullptr) {
    UnmapViewOfFile(g_bridge);
    g_bridge = nullptr;
  }
  g_bridgeNextTry = 0;  // the next XInput read opens a fresh view immediately
}

void OnXInputBackgroundEnabled() {
  // The game may already have disabled XInput before isolation started.
  if (g_real.enable != nullptr) g_real.enable(TRUE);
}

void OnXInputBackgroundDisabled() {
  // Give the game back the state it asked for.
  if (g_real.enable != nullptr && !g_gameWantsEnabled.load(std::memory_order_relaxed)) {
    g_real.enable(FALSE);
  }
}

}  // namespace inputsplit::hook
