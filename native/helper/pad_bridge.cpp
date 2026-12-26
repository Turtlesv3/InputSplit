#include "pad_bridge.h"

#include <setupapi.h>
// Older MinGW headers declare the HID functions without C linkage.
extern "C" {
#include <hidsdi.h>
}

#include <algorithm>
#include <atomic>
#include <chrono>
#include <cstddef>
#include <cstdio>
#include <cstring>
#include <limits>
#include <memory>
#include <mutex>
#include <string>
#include <thread>
#include <utility>
#include <vector>

#include "../common/hook_protocol.h"
#include "controllers.h"
#include "hid_reports.h"
#include "rpc.h"
#include "touchpad.h"
#include "util.h"
#include "virtual_pad_rules.h"

namespace inputsplit::helper {
namespace {

namespace proto = inputsplit::proto;

constexpr uint16_t kDefaultVirtualVendor = 0x045e;
constexpr uint16_t kDefaultVirtualProduct = 0x02ea;

constexpr uint8_t kNoBattery = 0xff;

constexpr auto kHeartbeatTick = std::chrono::milliseconds(proto::kPadBridgeHeartbeatMs);
constexpr int kScanEveryTicks = 20;  // rescan physical HID controllers every 2 s

const char* BatteryTypeName(uint8_t type) {
  switch (type) {
    case BATTERY_TYPE_WIRED: return "wired";
    case BATTERY_TYPE_ALKALINE: return "alkaline";
    case BATTERY_TYPE_NIMH: return "nimh";
    case BATTERY_TYPE_DISCONNECTED: return "disconnected";
    default: return "unknown";
  }
}

const char* BatteryLevelName(uint8_t level) {
  switch (level) {
    case BATTERY_LEVEL_EMPTY: return "empty";
    case BATTERY_LEVEL_LOW: return "low";
    case BATTERY_LEVEL_MEDIUM: return "medium";
    default: return "full";
  }
}

Json BatteryJson(uint8_t type, uint8_t level) {
  if (type == kNoBattery) return nullptr;
  return Json{{"type", BatteryTypeName(type)}, {"level", BatteryLevelName(level)}};
}

XINPUT_GAMEPAD ToGamepad(const PadReportState& report) {
  XINPUT_GAMEPAD pad{};
  pad.wButtons = report.buttons;
  pad.bLeftTrigger = report.leftTrigger;
  pad.bRightTrigger = report.rightTrigger;
  pad.sThumbLX = report.thumbLX;
  pad.sThumbLY = report.thumbLY;
  pad.sThumbRX = report.thumbRX;
  pad.sThumbRY = report.thumbRY;
  return pad;
}

struct Device {
  std::wstring path;
  Kind kind = Kind::DualShock4;
  bool bluetooth = false;
  uint16_t vendorId = 0;
  uint16_t productId = 0;
  int slot = -1;
  UniqueHandle handle;
  DWORD inputLength = 0;
  DWORD outputLength = 0;
  DWORD openRwError = 0;
  DWORD openRoError = 0;
  int batteryPercent = -1;
  TouchpadState touchpad;
  std::atomic<bool> stop{false};
  std::thread thread;
};

struct BatteryStatus {
  uint8_t type = kNoBattery;
  uint8_t level = BATTERY_LEVEL_FULL;
};

BatteryStatus BatteryStatusFor(const Device& device) {
  if (!device.bluetooth) return {BATTERY_TYPE_WIRED, BATTERY_LEVEL_FULL};
  if (device.batteryPercent < 0) return {kNoBattery, BATTERY_LEVEL_FULL};
  uint8_t level = BATTERY_LEVEL_FULL;
  if (device.batteryPercent <= 5) level = BATTERY_LEVEL_EMPTY;
  else if (device.batteryPercent <= 20) level = BATTERY_LEVEL_LOW;
  else if (device.batteryPercent <= 50) level = BATTERY_LEVEL_MEDIUM;
  return {BATTERY_TYPE_ALKALINE, level};
}

struct VirtualPad {
  bool present = false;
  uint32_t ownerPid = 0;
  UniqueHandle ownerHandle;
  std::string name;
  TouchpadState touchpad;
};

struct Found {
  std::wstring path;
  uint16_t vendorId;
  uint16_t productId;
};

std::mutex g_lifecycleMutex;
std::mutex g_mutex;
std::atomic<bool> g_enabled{false};
std::thread g_scanner;
std::vector<std::unique_ptr<Device>> g_devices;
VirtualPad g_virtualPads[proto::kControllerSlots];
const void* g_slotOwner[proto::kControllerSlots] = {};
UniqueHandle g_section;
proto::PadBridgeMemory* g_memory = nullptr;
std::wstring g_reportedOpenFailure;
ULONGLONG g_reportedOpenFailureAt = 0;

std::string DeviceLabel(uint16_t vendorId, uint16_t productId) {
  char ids[16];
  std::snprintf(ids, sizeof(ids), "%04x:%04x", vendorId, productId);
  const char* name = "controller";
  Kind kind = Kind::DualShock4;
  if (KindOf(vendorId, productId, kind)) name = KindName(kind);
  return std::string(name) + " (" + ids + ")";
}

std::string SlotLabel(const Device& device) {
  return "XInput slot " + std::to_string(device.slot) + ", " +
         DeviceLabel(device.vendorId, device.productId);
}

void RefreshHeartbeatLocked() {
  if (g_memory != nullptr) g_memory->heartbeat = GetTickCount64();
}

// Clears one shared-memory slot (keeps its seqlock sequence even for the hook).
void ClearSlotLocked(int slot) {
  if (g_memory == nullptr || slot < 0 || slot >= static_cast<int>(proto::kControllerSlots)) return;
  proto::BridgedPad& entry = g_memory->slots[slot];
  auto* sequence = reinterpret_cast<volatile LONG*>(&entry.sequence);
  InterlockedIncrement(sequence);
  std::memset(static_cast<void*>(&entry.connected), 0,
              sizeof(proto::BridgedPad) - offsetof(proto::BridgedPad, connected));
  InterlockedIncrement(sequence);
}

bool SlotUsedLocked(int slot) {
  if (slot < 0 || slot >= static_cast<int>(proto::kControllerSlots)) return false;
  if (g_virtualPads[slot].present) return true;
  return std::any_of(g_devices.begin(), g_devices.end(),
                     [slot](const auto& device) { return device->slot == slot; });
}

void PublishPhysicalLocked(Device& device, const XINPUT_GAMEPAD* pad) {
  if (g_memory == nullptr || device.slot < 0 || device.slot >= static_cast<int>(proto::kControllerSlots)) return;
  if (g_slotOwner[device.slot] != &device) return;
  proto::BridgedPad& entry = g_memory->slots[device.slot];
  const BatteryStatus battery = BatteryStatusFor(device);
  auto* sequence = reinterpret_cast<volatile LONG*>(&entry.sequence);
  InterlockedIncrement(sequence);
  entry.connected = 1;
  if (pad != nullptr) {
    entry.packet++;
    entry.buttons = pad->wButtons;
    entry.leftTrigger = pad->bLeftTrigger;
    entry.rightTrigger = pad->bRightTrigger;
    entry.thumbLX = pad->sThumbLX;
    entry.thumbLY = pad->sThumbLY;
    entry.thumbRX = pad->sThumbRX;
    entry.thumbRY = pad->sThumbRY;
  }
  entry.vendorId = device.vendorId;
  entry.productId = device.productId;
  entry.batteryType = battery.type;
  entry.batteryLevel = battery.level;
  entry.wireless = device.bluetooth ? 1 : 0;
  entry.flags = 0;
  entry.ownerPid = 0;
  InterlockedIncrement(sequence);
  RefreshHeartbeatLocked();
}

Json TouchContactJson(const TouchContact& contact) {
  return Json{{"id", contact.id},
              {"active", contact.active},
              {"x", contact.x},
              {"y", contact.y}};
}

Json TouchpadJson(const TouchpadState& pad) {
  return Json{{"click", pad.click},
              {"width", pad.width},
              {"height", pad.height},
              {"contacts", Json::array({TouchContactJson(pad.contacts[0]),
                                        TouchContactJson(pad.contacts[1])})}};
}

Json PhysicalPadJsonLocked(const Device& device) {
  const BatteryStatus battery = BatteryStatusFor(device);
  bool connected = false;
  Json state = Json::object();
  if (g_memory != nullptr && device.slot >= 0 && device.slot < static_cast<int>(proto::kControllerSlots)) {
    const proto::BridgedPad& entry = g_memory->slots[device.slot];
    connected = entry.connected != 0;
    state = Json{{"buttons", entry.buttons},
                 {"leftTrigger", entry.leftTrigger},
                 {"rightTrigger", entry.rightTrigger},
                 {"thumbLX", entry.thumbLX},
                 {"thumbLY", entry.thumbLY},
                 {"thumbRX", entry.thumbRX},
                 {"thumbRY", entry.thumbRY},
                 {"packet", entry.packet}};
    if (device.touchpad.supported) state["touchpad"] = TouchpadJson(device.touchpad);
  }
  return Json{{"slot", device.slot},
              {"vendorId", device.vendorId},
              {"productId", device.productId},
              {"wireless", device.bluetooth},
              {"battery", BatteryJson(battery.type, battery.level)},
              {"virtual", false},
              {"touchpad", device.touchpad.supported},
              {"connected", connected},
              {"name", KindName(device.kind)},
              {"state", state}};
}

Json VirtualPadJsonLocked(int slot) {
  const VirtualPad& pad = g_virtualPads[slot];
  Json state = Json::object();
  Json rumble = Json::object();
  bool connected = false;
  bool wireless = false;
  uint16_t vendorId = 0;
  uint16_t productId = 0;
  uint8_t batteryType = BATTERY_TYPE_WIRED;
  uint8_t batteryLevel = BATTERY_LEVEL_FULL;
  if (g_memory != nullptr) {
    const proto::BridgedPad& entry = g_memory->slots[slot];
    connected = entry.connected != 0;
    wireless = entry.wireless != 0;
    vendorId = entry.vendorId;
    productId = entry.productId;
    batteryType = entry.batteryType;
    batteryLevel = entry.batteryLevel;
    state = Json{{"buttons", entry.buttons},
                 {"leftTrigger", entry.leftTrigger},
                 {"rightTrigger", entry.rightTrigger},
                 {"thumbLX", entry.thumbLX},
                 {"thumbLY", entry.thumbLY},
                 {"thumbRX", entry.thumbRX},
                 {"thumbRY", entry.thumbRY},
                 {"packet", entry.packet}};
    rumble = Json{{"left", entry.rumbleLeft},
                  {"right", entry.rumbleRight},
                  {"sequence", entry.rumbleSequence}};
  }
  if (state.is_object()) state["touchpad"] = TouchpadJson(pad.touchpad);
  return Json{{"slot", slot},
              {"vendorId", vendorId},
              {"productId", productId},
              {"name", pad.name},
              {"ownerPid", pad.ownerPid},
              {"connected", connected},
              {"virtual", true},
              {"touchpad", pad.touchpad.supported},
              {"wireless", wireless},
              {"battery", BatteryJson(batteryType, batteryLevel)},
              {"state", state},
              {"rumble", rumble}};
}

constexpr ULONGLONG kBridgeStaleMs = proto::kPadBridgeStaleMs;

std::wstring BridgeSectionName() {
  wchar_t overrideName[256] = {};
  const DWORD length =
      GetEnvironmentVariableW(L"INPUTSPLIT_PAD_BRIDGE_NAME", overrideName, 256);
  if (length > 0 && length < 256) return std::wstring(overrideName, length);
  return proto::kPadBridgeName;
}

bool ProcessIsLive(uint32_t pid, uint64_t startTime) {
  if (pid == 0) return false;
  UniqueHandle process(OpenProcess(SYNCHRONIZE | PROCESS_QUERY_LIMITED_INFORMATION, FALSE, pid));
  if (!process.valid()) return false;
  if (WaitForSingleObject(process.get(), 0) != WAIT_TIMEOUT) return false;
  if (startTime == 0) return true;
  FILETIME creation{}, exit{}, kernel{}, user{};
  if (!GetProcessTimes(process.get(), &creation, &exit, &kernel, &user)) return false;
  ULARGE_INTEGER value{};
  value.LowPart = creation.dwLowDateTime;
  value.HighPart = creation.dwHighDateTime;
  return value.QuadPart == startTime;
}

bool EnsureMemoryLocked() {
  if (g_memory != nullptr) return true;
  const std::wstring sectionName = BridgeSectionName();
  UniqueHandle mutex(CreateMutexW(nullptr, FALSE, (sectionName + L".Lock").c_str()));
  if (!mutex.valid()) {
    LogEvent("error", "Pad bridge: could not create the section mutex (Windows error " +
                          std::to_string(GetLastError()) + ")");
    return false;
  }
  const DWORD wait = WaitForSingleObject(mutex.get(), 2000);
  if (wait != WAIT_OBJECT_0 && wait != WAIT_ABANDONED) {
    LogEvent("error", "Pad bridge: timed out waiting for the section mutex");
    return false;
  }
  struct MutexRelease {
    HANDLE handle;
    ~MutexRelease() { ReleaseMutex(handle); }
  } mutexRelease{mutex.get()};

  HANDLE section = CreateFileMappingW(INVALID_HANDLE_VALUE, nullptr, PAGE_READWRITE, 0,
                                      sizeof(proto::PadBridgeMemory), sectionName.c_str());
  if (section == nullptr) {
    LogEvent("error", "Pad bridge: could not create shared memory (Windows error " +
                          std::to_string(GetLastError()) + ")");
    return false;
  }
  const bool existed = GetLastError() == ERROR_ALREADY_EXISTS;
  void* view =
      MapViewOfFile(section, FILE_MAP_ALL_ACCESS, 0, 0, sizeof(proto::PadBridgeMemory));
  if (view == nullptr) {
    DWORD error = GetLastError();
    CloseHandle(section);
    LogEvent("error", "Pad bridge: could not map shared memory (Windows error " +
                          std::to_string(error) + ")");
    return false;
  }
  auto* memory = static_cast<proto::PadBridgeMemory*>(view);
  uint32_t generation = 1;
  if (existed && memory->magic == proto::kPadBridgeMagic &&
      memory->version == proto::kProtocolVersion) {
    const ULONGLONG now = GetTickCount64();
    const ULONGLONG heartbeat = memory->heartbeat;
    if (memory->ownerPid != 0 && heartbeat != 0 && now >= heartbeat &&
        now - heartbeat < kBridgeStaleMs &&
        ProcessIsLive(memory->ownerPid, memory->ownerStartTime)) {
      const uint32_t ownerPid = memory->ownerPid;
      UnmapViewOfFile(view);
      CloseHandle(section);
      LogEvent("error", "Pad bridge: shared memory is owned by a running helper (process " +
                            std::to_string(ownerPid) + "); leaving the bridge disabled");
      return false;
    }
    generation = memory->generation + 1;
    if (generation == 0) generation = 1;
  }
  std::memset(memory, 0, sizeof(*memory));
  memory->magic = proto::kPadBridgeMagic;
  memory->version = proto::kProtocolVersion;
  memory->ownerPid = GetCurrentProcessId();
  memory->generation = generation;
  memory->heartbeat = GetTickCount64();
  memory->heartbeatIntervalMs = static_cast<uint32_t>(kHeartbeatTick.count());
  FILETIME creation{}, exit{}, kernel{}, user{};
  if (GetProcessTimes(GetCurrentProcess(), &creation, &exit, &kernel, &user)) {
    ULARGE_INTEGER value{};
    value.LowPart = creation.dwLowDateTime;
    value.HighPart = creation.dwHighDateTime;
    memory->ownerStartTime = value.QuadPart;
  }
  g_section.reset(section);
  g_memory = memory;
  return true;
}

bool WriteOutput(Device& device, const uint8_t* data, DWORD size) {
  if (!device.handle.valid() || device.outputLength == 0 || data == nullptr || size == 0) {
    return false;
  }
  OVERLAPPED overlapped{};
  UniqueHandle event(CreateEventW(nullptr, TRUE, FALSE, nullptr));
  if (!event.valid()) return false;
  overlapped.hEvent = event.get();
  DWORD written = 0;
  if (WriteFile(device.handle.get(), data, size, &written, &overlapped)) return true;
  if (GetLastError() != ERROR_IO_PENDING) return false;
  if (WaitForSingleObject(event.get(), 100) != WAIT_OBJECT_0) {
    CancelIoEx(device.handle.get(), &overlapped);
    WaitForSingleObject(event.get(), 100);
    return false;
  }
  return GetOverlappedResult(device.handle.get(), &overlapped, &written, FALSE) != FALSE;
}

uint32_t Crc32(uint32_t crc, const uint8_t* data, size_t length) {
  crc = ~crc;
  for (size_t i = 0; i < length; ++i) {
    crc ^= data[i];
    for (int bit = 0; bit < 8; ++bit) {
      crc = (crc >> 1) ^ (0xedb88320u & (0u - (crc & 1u)));
    }
  }
  return ~crc;
}

void StoreCrc32(uint8_t* report, size_t size) {
  uint8_t header = 0xa2;  // HIDP Bluetooth header, part of the checksum
  uint32_t crc = Crc32(0, &header, 1);
  crc = Crc32(crc, report, size - sizeof(crc));
  std::memcpy(report + size - sizeof(crc), &crc, sizeof(crc));
}

// Vibration for DualShock 3/4 and DualSense over USB and Bluetooth. Switch Pro has no
// output report the bridge can use. DS4/DS5 Bluetooth reports carry a CRC32 trailer.
bool SendRumble(Device& device, uint16_t left, uint16_t right) {
  if (device.outputLength == 0) return false;
  const uint8_t leftByte = static_cast<uint8_t>(left >> 8);
  const uint8_t rightByte = static_cast<uint8_t>(right >> 8);
  if (device.kind == Kind::DualShock3) {
    uint8_t data[49] = {};
    const uint8_t effects[36] = {
        0x01, 0xff, 0x00, 0xff, 0x00, 0x00, 0x00, 0x00, 0x00,
        0x00, 0xff, 0x27, 0x10, 0x00, 0x32, 0xff, 0x27, 0x10,
        0x00, 0x32, 0xff, 0x27, 0x10, 0x00, 0x32, 0xff, 0x27,
        0x10, 0x00, 0x32, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
    };
    data[0] = 0x01;  // effects report
    std::memcpy(data + 1, effects, sizeof(effects));
    data[1 + 2] = rightByte != 0 ? 1 : 0;
    data[1 + 4] = leftByte;
    data[1 + 9] = 0x02;  // player 1 LED
    return WriteOutput(device, data, sizeof(data));
  }
  if (device.kind == Kind::DualShock4) {
    uint8_t data[78] = {};
    if (device.bluetooth) {
      data[0] = 0x11;   // Bluetooth effects report
      data[1] = 0xc4;   // HID + CRC magic, 4 ms report interval
      data[3] = 0x01;   // rumble only
      data[6] = rightByte;
      data[7] = leftByte;
      StoreCrc32(data, 78);
      return WriteOutput(device, data, 78);
    }
    data[0] = 0x05;  // USB effects report
    data[1] = 0x01;  // rumble only
    data[4] = rightByte;
    data[5] = leftByte;
    return WriteOutput(device, data, 32);
  }
  if (device.kind == Kind::DualSense) {
    uint8_t data[78] = {};
    if (device.bluetooth) {
      data[0] = 0x31;  // Bluetooth effects report
      data[1] = 0x00;
      data[2] = 0x10;
      data[3] = 0x03;  // enable rumble emulation, disable audio haptics
      data[5] = rightByte;
      data[6] = leftByte;
      StoreCrc32(data, 78);
      return WriteOutput(device, data, 78);
    }
    data[0] = 0x02;  // USB effects report
    data[1] = 0x03;
    data[3] = rightByte;
    data[4] = leftByte;
    return WriteOutput(device, data, 48);
  }
  return false;
}

void InitDevice(Device& device) {
  if (device.kind != Kind::DualShock3 || !device.handle.valid()) return;
  if (device.bluetooth) {
    uint8_t data[5] = {0xf4, 0x42, 0x03, 0x00, 0x00};
    HidD_SetFeature(device.handle.get(), data, sizeof(data));
    return;
  }
  // USB: read the two feature reports SDL reads to put the pad into report mode.
  uint8_t report[17] = {};
  report[0] = 0xf2;
  HidD_GetFeature(device.handle.get(), report, sizeof(report));
  uint8_t report2[8] = {};
  report2[0] = 0xf5;
  HidD_GetFeature(device.handle.get(), report2, sizeof(report2));
  const uint8_t one = 0;
  WriteOutput(device, &one, 1);
}

std::string ReportHeader(const uint8_t* data, DWORD bytes) {
  char head[64];
  std::snprintf(head, sizeof(head), "id=0x%02x, %lu bytes", bytes > 0 ? data[0] : 0,
                static_cast<unsigned long>(bytes));
  return head;
}

// Reads the latest rumble request for this device's slot. Caller holds g_mutex.
bool TakeRumbleLocked(Device& device, uint32_t& lastSequence, uint16_t& left,
                      uint16_t& right) {
  if (g_memory == nullptr || device.slot < 0 || device.slot >= static_cast<int>(proto::kControllerSlots)) return false;
  if (g_slotOwner[device.slot] != &device) return false;
  const proto::BridgedPad& entry = g_memory->slots[device.slot];
  if (entry.rumbleSequence == lastSequence) return false;
  lastSequence = entry.rumbleSequence;
  if (entry.connected == 0) return false;
  left = entry.rumbleLeft;
  right = entry.rumbleRight;
  return true;
}

void ReadLoop(Device* device) {
  std::vector<uint8_t> buffer(device->inputLength);
  UniqueHandle event(CreateEventW(nullptr, TRUE, FALSE, nullptr));
  uint32_t lastRumble = 0;
  bool loggedFirstReport = false;
  bool loggedUnknownReport = false;
  DWORD readError = 0;
  while (!device->stop.load()) {
    OVERLAPPED overlapped{};
    overlapped.hEvent = event.get();
    ResetEvent(event.get());
    DWORD bytes = 0;
    BOOL immediate = ReadFile(device->handle.get(), buffer.data(),
                              static_cast<DWORD>(buffer.size()), &bytes, &overlapped);
    bool ready = immediate != FALSE;
    if (!ready) {
      DWORD error = GetLastError();
      if (error != ERROR_IO_PENDING) {
        readError = error;
        break;
      }
      while (!device->stop.load()) {
        DWORD wait = WaitForSingleObject(event.get(), 20);
        if (wait == WAIT_OBJECT_0) {
          ready = true;
          break;
        }
        if (wait != WAIT_TIMEOUT) break;
        uint16_t left = 0;
        uint16_t right = 0;
        bool haveRumble = false;
        {
          std::lock_guard<std::mutex> lock(g_mutex);
          haveRumble = TakeRumbleLocked(*device, lastRumble, left, right);
        }
        if (haveRumble) SendRumble(*device, left, right);
      }
      if (!ready) {
        CancelIoEx(device->handle.get(), &overlapped);
        GetOverlappedResult(device->handle.get(), &overlapped, &bytes, TRUE);
        break;
      }
      if (!GetOverlappedResult(device->handle.get(), &overlapped, &bytes, FALSE)) {
        readError = GetLastError();
        break;
      }
    }
    if (bytes == 0) continue;
    if (!loggedFirstReport) {
      loggedFirstReport = true;
      LogEvent("info", "Pad bridge: first report from " + SlotLabel(*device) + " (" +
                           ReportHeader(buffer.data(), bytes) + ")");
    }
    PadReportState report{};
    TouchpadState touchpad{};
    if (ParseReport(device->kind, buffer.data(), bytes, report, touchpad)) {
      int batteryPercent = -1;
      const bool haveBattery = BatteryFromReport(device->kind, buffer.data(), bytes, batteryPercent);
      const XINPUT_GAMEPAD pad = ToGamepad(report);
      {
        std::lock_guard<std::mutex> lock(g_mutex);
        if (device->slot >= 0 && g_slotOwner[device->slot] == device) {
          if (haveBattery) device->batteryPercent = batteryPercent;
          device->touchpad = touchpad;
        }
        PublishPhysicalLocked(*device, &pad);
      }
    } else if (!loggedUnknownReport) {
      loggedUnknownReport = true;
      LogEvent("warn", "Pad bridge: unrecognised report " +
                           ReportHeader(buffer.data(), bytes) + " from " + SlotLabel(*device));
    }
    uint16_t left = 0;
    uint16_t right = 0;
    bool haveRumble = false;
    {
      std::lock_guard<std::mutex> lock(g_mutex);
      haveRumble = TakeRumbleLocked(*device, lastRumble, left, right);
    }
    if (haveRumble) SendRumble(*device, left, right);
  }
  if (readError != 0) {
    LogEvent("warn", "Pad bridge: " + SlotLabel(*device) +
                         " disconnected (read failed, Windows error " +
                         std::to_string(readError) + ")");
  }
  device->stop.store(true);  // the scanner removes it
  // Free the slot now instead of at the next 2-second scan, so the hook stops reporting the
  // last held buttons/stick as still connected right after an unplug.
  bool released = false;
  {
    std::lock_guard<std::mutex> lock(g_mutex);
    if (device->slot >= 0 && device->slot < static_cast<int>(proto::kControllerSlots) && g_slotOwner[device->slot] == device) {
      g_slotOwner[device->slot] = nullptr;
      ClearSlotLocked(device->slot);
      released = true;
    }
  }
  if (released) ControllerMonitor::Instance().MarkChanged();
}

std::vector<Found> FindControllers() {
  std::vector<Found> found;
  GUID hidGuid;
  HidD_GetHidGuid(&hidGuid);
  HDEVINFO set =
      SetupDiGetClassDevsW(&hidGuid, nullptr, nullptr, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
  if (set == INVALID_HANDLE_VALUE) return found;
  SP_DEVICE_INTERFACE_DATA iface{};
  iface.cbSize = sizeof(iface);
  for (DWORD i = 0; SetupDiEnumDeviceInterfaces(set, nullptr, &hidGuid, i, &iface); ++i) {
    DWORD size = 0;
    SetupDiGetDeviceInterfaceDetailW(set, &iface, nullptr, 0, &size, nullptr);
    if (size == 0) continue;
    std::vector<BYTE> storage(size);
    auto* detail = reinterpret_cast<SP_DEVICE_INTERFACE_DETAIL_DATA_W*>(storage.data());
    detail->cbSize = sizeof(SP_DEVICE_INTERFACE_DETAIL_DATA_W);
    if (!SetupDiGetDeviceInterfaceDetailW(set, &iface, detail, size, nullptr, nullptr)) continue;
    HANDLE probe = CreateFileW(detail->DevicePath, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr,
                               OPEN_EXISTING, 0, nullptr);
    if (probe == INVALID_HANDLE_VALUE) continue;
    HIDD_ATTRIBUTES attributes{};
    attributes.Size = sizeof(attributes);
    Kind kind = Kind::DualShock4;
    if (HidD_GetAttributes(probe, &attributes) &&
        KindOf(attributes.VendorID, attributes.ProductID, kind)) {
      found.push_back({detail->DevicePath, attributes.VendorID, attributes.ProductID});
    }
    CloseHandle(probe);
  }
  SetupDiDestroyDeviceInfoList(set);
  return found;
}

bool OpenDevice(Device& device) {
  HANDLE handle = CreateFileW(device.path.c_str(), GENERIC_READ | GENERIC_WRITE,
                              FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_EXISTING,
                              FILE_FLAG_OVERLAPPED, nullptr);
  if (handle == INVALID_HANDLE_VALUE) {
    device.openRwError = GetLastError();
    // Read-only still gives input (no vibration).
    handle = CreateFileW(device.path.c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE,
                         nullptr, OPEN_EXISTING, FILE_FLAG_OVERLAPPED, nullptr);
    if (handle == INVALID_HANDLE_VALUE) {
      device.openRoError = GetLastError();
      return false;
    }
  }
  device.handle.reset(handle);
  PHIDP_PREPARSED_DATA preparsed = nullptr;
  if (!HidD_GetPreparsedData(handle, &preparsed)) return false;
  HIDP_CAPS caps{};
  bool ok = HidP_GetCaps(preparsed, &caps) == HIDP_STATUS_SUCCESS;
  HidD_FreePreparsedData(preparsed);
  if (!ok || caps.InputReportByteLength == 0) return false;
  device.inputLength = caps.InputReportByteLength;
  device.outputLength = caps.OutputReportByteLength;
  // Bluetooth HID paths carry the HID-over-Bluetooth service id.
  std::wstring lower = ToLower(device.path);
  device.bluetooth = lower.find(L"00001124-0000-1000-8000-00805f9b34fb") != std::wstring::npos;
  return true;
}

void Scan() {
  // XInput slots first, without our lock (see SlotConnected).
  bool realTaken[proto::kControllerSlots];
  for (int slot = 0; slot < static_cast<int>(proto::kControllerSlots); ++slot) {
    realTaken[slot] = ControllerMonitor::Instance().SlotConnected(slot);
  }
  std::vector<Found> found = FindControllers();
  bool changed = false;
  std::vector<std::pair<std::string, std::string>> logs;
  std::vector<std::unique_ptr<Device>> removed;
  std::vector<std::wstring> stoppedPaths;
  {
    std::lock_guard<std::mutex> lock(g_mutex);
    if (!g_enabled || g_memory == nullptr) return;
    // Drop controllers whose reader stopped (unplugged) or that vanished.
    for (auto it = g_devices.begin(); it != g_devices.end();) {
      Device& device = **it;
      bool present = std::any_of(found.begin(), found.end(),
                                 [&](const Found& f) { return f.path == device.path; });
      if (device.stop.load() || !present) {
        device.stop.store(true);
        const int slot = device.slot;
        if (slot >= 0 && slot < static_cast<int>(proto::kControllerSlots) && g_slotOwner[slot] == &device) {
          g_slotOwner[slot] = nullptr;
          ClearSlotLocked(slot);
        }
        if (device.stop.load() && present) stoppedPaths.push_back(device.path);
        logs.emplace_back("info", "Pad bridge: " + DeviceLabel(device.vendorId, device.productId) +
                                      (slot >= 0 && slot < static_cast<int>(proto::kControllerSlots)
                                           ? " disconnected from XInput slot " + std::to_string(slot)
                                           : " disconnected"));
        removed.push_back(std::move(*it));
        it = g_devices.erase(it);
        changed = true;
      } else {
        ++it;
      }
    }
    // A real XInput controller that appears in a bridged pad's slot owns that slot (XInput
    // user index N always reads the real controller in slot N). Release the bridge pad's
    // claim first, then give released pads the lowest slot no real controller, virtual pad
    // or other bridge pad uses.
    for (const auto& devicePtr : g_devices) {
      Device& device = *devicePtr;
      const int slot = device.slot;
      if (slot < 0 || slot >= static_cast<int>(proto::kControllerSlots) || !realTaken[slot]) continue;
      if (g_slotOwner[slot] == &device) {
        g_slotOwner[slot] = nullptr;
        ClearSlotLocked(slot);
      }
      device.slot = -1;
      changed = true;
    }
    for (const auto& devicePtr : g_devices) {
      Device& device = *devicePtr;
      if (device.slot >= 0) continue;
      int target = -1;
      for (int s = 0; s < static_cast<int>(proto::kControllerSlots) && target < 0; ++s) {
        if (!realTaken[s] && !g_virtualPads[s].present && g_slotOwner[s] == nullptr) target = s;
      }
      if (target < 0) continue;
      device.slot = target;
      g_slotOwner[target] = &device;
      PublishPhysicalLocked(device, nullptr);
      changed = true;
      logs.emplace_back("info", "Pad bridge: " + DeviceLabel(device.vendorId, device.productId) +
                                    " now bridged to XInput slot " + std::to_string(target));
    }
    bool taken[proto::kControllerSlots];
    for (int slot = 0; slot < static_cast<int>(proto::kControllerSlots); ++slot) {
      taken[slot] =
          realTaken[slot] || g_virtualPads[slot].present || g_slotOwner[slot] != nullptr;
    }
    for (const auto& device : g_devices) {
      if (device->slot >= 0 && device->slot < static_cast<int>(proto::kControllerSlots)) taken[device->slot] = true;
    }
    for (const Found& f : found) {
      bool known = std::any_of(g_devices.begin(), g_devices.end(),
                               [&](const auto& d) { return d->path == f.path; });
      if (known) continue;
      bool coolingDown = std::any_of(stoppedPaths.begin(), stoppedPaths.end(),
                                     [&](const std::wstring& path) { return path == f.path; });
      if (coolingDown) continue;
      int slot = -1;
      for (int s = 0; s < static_cast<int>(proto::kControllerSlots) && slot < 0; ++s) {
        if (!taken[s]) slot = s;
      }
      if (slot < 0) break;  // every XInput slot is in use
      auto device = std::make_unique<Device>();
      device->path = f.path;
      device->vendorId = f.vendorId;
      device->productId = f.productId;
      KindOf(f.vendorId, f.productId, device->kind);
      if (!OpenDevice(*device)) {
        // Retried every scan; log only when the failing device changes or once a minute.
        ULONGLONG now = GetTickCount64();
        if (g_reportedOpenFailure != f.path || now - g_reportedOpenFailureAt >= 60000) {
          g_reportedOpenFailure = f.path;
          g_reportedOpenFailureAt = now;
          char errors[96];
          std::snprintf(errors, sizeof(errors),
                        " (read/write error %lu, read-only error %lu)",
                        static_cast<unsigned long>(device->openRwError),
                        static_cast<unsigned long>(device->openRoError));
          logs.emplace_back("warn", "Pad bridge: found " + DeviceLabel(f.vendorId, f.productId) +
                                        " but could not open it" + errors +
                                        "; another program may be holding it exclusively");
        }
        continue;
      }
      InitDevice(*device);
      device->slot = slot;
      taken[slot] = true;
      g_slotOwner[slot] = device.get();
      PublishPhysicalLocked(*device, nullptr);
      device->thread = std::thread(ReadLoop, device.get());
      const bool bluetooth = device->bluetooth;
      const std::string description = DeviceLabel(f.vendorId, f.productId);
      g_devices.push_back(std::move(device));
      changed = true;
      g_reportedOpenFailure.clear();
      logs.emplace_back("info", "Pad bridge: opened " + description + " on XInput slot " +
                                    std::to_string(slot) + (bluetooth ? " (Bluetooth)" : " (USB)"));
    }
    RefreshHeartbeatLocked();
  }
  for (auto& device : removed) {
    if (device != nullptr && device->thread.joinable()) device->thread.join();
  }
  removed.clear();
  for (const auto& entry : logs) LogEvent(entry.first, entry.second);
  if (changed) ControllerMonitor::Instance().MarkChanged();
}

// Destroys virtual pads whose owner process has exited. Called from the scanner tick.
bool ExpireVirtualPads() {
  bool changed = false;
  std::vector<std::string> logs;
  {
    std::lock_guard<std::mutex> lock(g_mutex);
    if (!g_enabled || g_memory == nullptr) return false;
    for (int slot = 0; slot < static_cast<int>(proto::kControllerSlots); ++slot) {
      VirtualPad& pad = g_virtualPads[slot];
      if (!pad.present || pad.ownerPid == GetCurrentProcessId() || !pad.ownerHandle.valid()) {
        continue;
      }
      if (WaitForSingleObject(pad.ownerHandle.get(), 0) != WAIT_OBJECT_0) continue;
      const uint32_t ownerPid = pad.ownerPid;
      ClearSlotLocked(slot);
      g_slotOwner[slot] = nullptr;
      pad.ownerHandle.reset();
      pad.present = false;
      pad.ownerPid = 0;
      pad.name.clear();
      pad.touchpad = TouchpadState{};
      changed = true;
      logs.push_back("Pad bridge: virtual pad in XInput slot " + std::to_string(slot) +
                     " released (owner process " + std::to_string(ownerPid) + " exited)");
    }
    RefreshHeartbeatLocked();
  }
  for (const std::string& message : logs) LogEvent("info", message);
  if (changed) ControllerMonitor::Instance().MarkChanged();
  return changed;
}

void ScannerLoop() {
  using Clock = std::chrono::steady_clock;
  auto nextTick = Clock::now();
  int tick = 0;
  while (g_enabled.load()) {
    ExpireVirtualPads();
    if (tick % kScanEveryTicks == 0) {
      Scan();
    } else {
      std::lock_guard<std::mutex> lock(g_mutex);
      RefreshHeartbeatLocked();
    }
    ++tick;
    nextTick += kHeartbeatTick;
    while (g_enabled.load()) {
      auto now = Clock::now();
      if (now >= nextTick) break;
      const auto remaining =
          std::chrono::duration_cast<std::chrono::milliseconds>(nextTick - now).count();
      std::this_thread::sleep_for(
          std::chrono::milliseconds((std::min)(remaining, static_cast<long long>(20))));
    }
  }
}

// Parsing helpers for the virtual-pad JSON parameters.
bool ReadIntegerField(const Json& object, const char* key, int64_t& out) {
  auto it = object.find(key);
  if (it == object.end() || it->is_null()) return false;
  if (!it->is_number_integer()) {
    throw HelperError{"invalidParams", std::string("'") + key + "' must be an integer."};
  }
  if (it->is_number_unsigned()) {
    const uint64_t value = it->get<uint64_t>();
    if (value > static_cast<uint64_t>((std::numeric_limits<int64_t>::max)())) {
      throw HelperError{"invalidParams", std::string("'") + key + "' is out of range."};
    }
    out = static_cast<int64_t>(value);
  } else {
    out = it->get<int64_t>();
  }
  return true;
}

bool ReadInteger(const Json& params, const char* key, int64_t& out) {
  return ReadIntegerField(params, key, out);
}

bool ReadBool(const Json& params, const char* key, bool& out) {
  auto it = params.find(key);
  if (it == params.end() || it->is_null()) return false;
  if (!it->is_boolean()) {
    throw HelperError{"invalidParams", std::string("'") + key + "' must be a boolean."};
  }
  out = it->get<bool>();
  return true;
}

bool ReadString(const Json& params, const char* key, std::string& out) {
  auto it = params.find(key);
  if (it == params.end() || it->is_null()) return false;
  if (!it->is_string()) {
    throw HelperError{"invalidParams", std::string("'") + key + "' must be a string."};
  }
  out = it->get<std::string>();
  return true;
}

// Applies a `touchpad` parameter object onto `state` (partial update: click, width, height,
// and/or a replacement contacts array of 0..2 entries). Returns true when anything changed.
bool ApplyTouchpadParams(const Json& params, TouchpadState& state) {
  auto it = params.find("touchpad");
  if (it == params.end() || it->is_null()) return false;
  if (!it->is_object()) {
    throw HelperError{"invalidParams", "'touchpad' must be an object."};
  }
  const Json& pad = *it;
  TouchpadState next = state;
  auto click = pad.find("click");
  if (click != pad.end() && !click->is_null()) {
    if (!click->is_boolean()) {
      throw HelperError{"invalidParams", "'touchpad.click' must be a boolean."};
    }
    next.click = click->get<bool>();
  }
  int64_t number = 0;
  if (ReadIntegerField(pad, "width", number)) {
    if (!IsValidTouchpadDimension(number)) {
      throw HelperError{"invalidParams", "'touchpad.width' must be 1..4096."};
    }
    next.width = static_cast<uint16_t>(number);
  }
  if (ReadIntegerField(pad, "height", number)) {
    if (!IsValidTouchpadDimension(number)) {
      throw HelperError{"invalidParams", "'touchpad.height' must be 1..4096."};
    }
    next.height = static_cast<uint16_t>(number);
  }
  auto contacts = pad.find("contacts");
  if (contacts != pad.end() && !contacts->is_null()) {
    if (!contacts->is_array()) {
      throw HelperError{"invalidParams", "'touchpad.contacts' must be an array."};
    }
    if (!IsValidTouchContactCount(contacts->size())) {
      throw HelperError{"invalidParams", "'touchpad.contacts' allows at most two contacts."};
    }
    TouchContact fresh[2];
    size_t index = 0;
    for (const Json& item : *contacts) {
      if (!item.is_object()) {
        throw HelperError{"invalidParams", "Each touchpad contact must be an object."};
      }
      auto active = item.find("active");
      if (active != item.end() && !active->is_null()) {
        if (!active->is_boolean()) {
          throw HelperError{"invalidParams", "'touchpad.contacts[].active' must be a boolean."};
        }
        fresh[index].active = active->get<bool>();
      }
      if (ReadIntegerField(item, "id", number)) {
        if (!IsValidTouchContactId(number)) {
          throw HelperError{"invalidParams", "'touchpad.contacts[].id' must be 0..127."};
        }
        fresh[index].id = static_cast<uint8_t>(number);
      }
      if (ReadIntegerField(item, "x", number)) {
        if (!IsValidTouchContactCoordinate(number)) {
          throw HelperError{"invalidParams", "'touchpad.contacts[].x' must be 0..4095."};
        }
        fresh[index].x = static_cast<uint16_t>(number);
      }
      if (ReadIntegerField(item, "y", number)) {
        if (!IsValidTouchContactCoordinate(number)) {
          throw HelperError{"invalidParams", "'touchpad.contacts[].y' must be 0..4095."};
        }
        fresh[index].y = static_cast<uint16_t>(number);
      }
      ++index;
    }
    next.contacts[0] = fresh[0];
    next.contacts[1] = fresh[1];
  }
  const bool changed = next != state;
  state = next;
  return changed;
}

int ReadSlotParam(const Json& params) {
  int64_t value = 0;
  if (!ReadInteger(params, "slot", value) || value < 0 || value >= static_cast<int>(proto::kControllerSlots)) {
    throw HelperError{"invalidParams", "'slot' must be 0.." + std::to_string(proto::kControllerSlots - 1) + "."};
  }
  return static_cast<int>(value);
}

HANDLE OpenOwner(uint32_t ownerPid, bool selfAllowed) {
  if (ownerPid == 0) {
    throw HelperError{"ownerRequired", "Could not determine the owner process."};
  }
  if (!selfAllowed && ownerPid == GetCurrentProcessId()) {
    throw HelperError{"ownerRequired", "The helper process cannot own a virtual pad."};
  }
  HANDLE process =
      OpenProcess(SYNCHRONIZE | PROCESS_QUERY_LIMITED_INFORMATION, FALSE, ownerPid);
  if (process == nullptr) {
    throw HelperError{"ownerNotFound",
                      "Could not open the owner process " + std::to_string(ownerPid) +
                          " (Windows error " + std::to_string(GetLastError()) + ")."};
  }
  if (WaitForSingleObject(process, 0) == WAIT_OBJECT_0) {
    CloseHandle(process);
    throw HelperError{"ownerNotFound", "The owner process has already exited."};
  }
  return process;
}

// Authorizes a change to a virtual pad: the owning process itself, an explicit matching
// ownerPid, or the trusted app over stdio.
void CheckOwnerLocked(int slot, const Json& params, const PadCaller& caller) {
  const VirtualPad& pad = g_virtualPads[slot];
  int64_t explicitOwner = 0;
  const bool hasExplicit = ReadInteger(params, "ownerPid", explicitOwner);
  if (hasExplicit && !ExplicitOwnerMatches(explicitOwner, pad.ownerPid)) {
    throw HelperError{"notOwner", "ownerPid does not match this virtual pad."};
  }
  if (!hasExplicit && caller.fromControlPipe && caller.callerPid != pad.ownerPid) {
    throw HelperError{"notOwner", "This virtual pad belongs to another process."};
  }
}

}  // namespace

PadBridge& PadBridge::Instance() {
  static PadBridge instance;
  return instance;
}

bool PadBridge::enabled() const { return g_enabled.load(); }

bool PadBridge::HasAny() {
  std::lock_guard<std::mutex> lock(g_mutex);
  if (g_memory == nullptr) return false;
  for (int slot = 0; slot < static_cast<int>(proto::kControllerSlots); ++slot) {
    if (g_slotOwner[slot] != nullptr && g_memory->slots[slot].connected != 0) return true;
  }
  return false;
}

void PadBridge::SetEnabled(bool enabled) {
  std::lock_guard<std::mutex> lifecycle(g_lifecycleMutex);
  if (enabled == g_enabled.load()) return;
  if (enabled) {
    {
      std::lock_guard<std::mutex> lock(g_mutex);
      if (!EnsureMemoryLocked()) {
        g_enabled.store(false);
        return;
      }
      RefreshHeartbeatLocked();
    }
    if (g_scanner.joinable()) g_scanner.join();
    g_enabled.store(true);
    g_scanner = std::thread(ScannerLoop);
    return;
  }

  g_enabled.store(false);
  if (g_scanner.joinable()) g_scanner.join();
  std::vector<std::unique_ptr<Device>> devices;
  {
    std::lock_guard<std::mutex> lock(g_mutex);
    for (int slot = 0; slot < static_cast<int>(proto::kControllerSlots); ++slot) {
      ClearSlotLocked(slot);
      g_slotOwner[slot] = nullptr;
    }
    for (VirtualPad& pad : g_virtualPads) {
      pad.ownerHandle.reset();
      pad.present = false;
      pad.ownerPid = 0;
      pad.name.clear();
      pad.touchpad = TouchpadState{};
    }
    for (auto& device : g_devices) {
      device->stop.store(true);
      devices.push_back(std::move(device));
    }
    g_devices.clear();
    if (g_memory != nullptr) {
      g_memory->ownerPid = 0;
      g_memory->heartbeat = 0;
    }
  }
  for (auto& device : devices) {
    if (device != nullptr && device->thread.joinable()) device->thread.join();
  }
  devices.clear();
  {
    std::lock_guard<std::mutex> lock(g_mutex);
    if (g_memory != nullptr) {
      UnmapViewOfFile(g_memory);
      g_memory = nullptr;
    }
    g_section.reset();
  }
  ControllerMonitor::Instance().MarkChanged();
}

Json PadBridge::List() {
  std::lock_guard<std::mutex> lock(g_mutex);
  Json list = Json::array();
  if (g_memory == nullptr) return list;
  for (int slot = 0; slot < static_cast<int>(proto::kControllerSlots); ++slot) {
    if (g_virtualPads[slot].present) {
      list.push_back(VirtualPadJsonLocked(slot));
      continue;
    }
    for (const auto& device : g_devices) {
      if (device->slot == slot) {
        list.push_back(PhysicalPadJsonLocked(*device));
        break;
      }
    }
  }
  RefreshHeartbeatLocked();
  return list;
}

bool PadBridge::DescribeSlot(int slot, PadSlotDescription& out) {
  out = PadSlotDescription{};
  std::lock_guard<std::mutex> lock(g_mutex);
  if (g_memory == nullptr || slot < 0 || slot >= static_cast<int>(proto::kControllerSlots)) return false;
  const proto::BridgedPad& entry = g_memory->slots[slot];
  if (g_virtualPads[slot].present) {
    const VirtualPad& pad = g_virtualPads[slot];
    out.present = true;
    out.connected = entry.connected != 0;
    out.virtualPad = true;
    out.wireless = entry.wireless != 0;
    out.vendorId = entry.vendorId;
    out.productId = entry.productId;
    out.batteryType = entry.batteryType;
    out.batteryLevel = entry.batteryLevel;
    out.touchpad = pad.touchpad.supported;
    out.ownerPid = pad.ownerPid;
    out.name = pad.name;
    return true;
  }
  for (const auto& device : g_devices) {
    if (device->slot != slot) continue;
    const BatteryStatus battery = BatteryStatusFor(*device);
    out.present = true;
    out.connected = entry.connected != 0;
    out.virtualPad = false;
    out.wireless = device->bluetooth;
    out.vendorId = device->vendorId;
    out.productId = device->productId;
    out.batteryType = battery.type;
    out.batteryLevel = battery.level;
    out.touchpad = device->touchpad.supported;
    out.ownerPid = 0;
    out.name = KindName(device->kind);
    return true;
  }
  return false;
}

bool PadBridge::Read(int slot, XINPUT_STATE& state) {
  std::lock_guard<std::mutex> lock(g_mutex);
  if (g_memory == nullptr || slot < 0 || slot >= static_cast<int>(proto::kControllerSlots) || g_slotOwner[slot] == nullptr) return false;
  const proto::BridgedPad& entry = g_memory->slots[slot];
  if (entry.connected == 0) return false;
  state.dwPacketNumber = entry.packet;
  state.Gamepad.wButtons = entry.buttons;
  state.Gamepad.bLeftTrigger = entry.leftTrigger;
  state.Gamepad.bRightTrigger = entry.rightTrigger;
  state.Gamepad.sThumbLX = entry.thumbLX;
  state.Gamepad.sThumbLY = entry.thumbLY;
  state.Gamepad.sThumbRX = entry.thumbRX;
  state.Gamepad.sThumbRY = entry.thumbRY;
  return true;
}

bool PadBridge::ReadTouchpad(int slot, TouchpadState& out) {
  out = TouchpadState{};
  std::lock_guard<std::mutex> lock(g_mutex);
  if (g_memory == nullptr || slot < 0 || slot >= static_cast<int>(proto::kControllerSlots) || g_slotOwner[slot] == nullptr) return false;
  if (g_memory->slots[slot].connected == 0) return false;
  if (g_virtualPads[slot].present) {
    out = g_virtualPads[slot].touchpad;
    return out.supported;
  }
  for (const auto& device : g_devices) {
    if (device->slot != slot) continue;
    out = device->touchpad;
    return out.supported;
  }
  return false;
}

bool PadBridge::Rumble(int slot, uint16_t left, uint16_t right) {
  std::lock_guard<std::mutex> lock(g_mutex);
  if (g_memory == nullptr || slot < 0 || slot >= static_cast<int>(proto::kControllerSlots) || g_slotOwner[slot] == nullptr) {
    return false;
  }
  proto::BridgedPad& entry = g_memory->slots[slot];
  entry.rumbleLeft = left;
  entry.rumbleRight = right;
  MemoryBarrier();
  InterlockedIncrement(reinterpret_cast<volatile LONG*>(&entry.rumbleSequence));
  RefreshHeartbeatLocked();
  return true;
}

Json PadBridge::CreateVirtualPad(const Json& params, const PadCaller& caller) {
  if (!g_enabled.load()) {
    throw HelperError{"padBridgeDisabled", "Enable the pad bridge first."};
  }
  int64_t number = 0;
  uint16_t vendorId = kDefaultVirtualVendor;
  uint16_t productId = kDefaultVirtualProduct;
  if (ReadInteger(params, "vendorId", number)) {
    if (number < 0 || number > 0xffff) {
      throw HelperError{"invalidParams", "'vendorId' must be a 16-bit integer."};
    }
    vendorId = static_cast<uint16_t>(number);
  }
  if (ReadInteger(params, "productId", number)) {
    if (number < 0 || number > 0xffff) {
      throw HelperError{"invalidParams", "'productId' must be a 16-bit integer."};
    }
    productId = static_cast<uint16_t>(number);
  }
  std::string name = "Virtual pad";
  ReadString(params, "name", name);
  bool connected = true;
  ReadBool(params, "connected", connected);
  TouchpadState touchpad;
  touchpad.supported = true;
  touchpad.width = kVirtualTouchWidth;
  touchpad.height = kVirtualTouchHeight;
  ApplyTouchpadParams(params, touchpad);
  int requestedSlot = -1;
  if (ReadInteger(params, "slot", number)) {
    if (number < 0 || number >= static_cast<int>(proto::kControllerSlots)) {
      throw HelperError{"invalidParams", "'slot' must be 0.." + std::to_string(proto::kControllerSlots - 1) + "."};
    }
    requestedSlot = static_cast<int>(number);
  }
  uint32_t ownerPid = 0;
  if (ReadInteger(params, "ownerPid", number)) {
    if (!IsValidProcessId(number)) {
      throw HelperError{"invalidParams", "'ownerPid' must be a process id."};
    }
    ownerPid = static_cast<uint32_t>(number);
  } else if (caller.fromControlPipe) {
    ownerPid = caller.callerPid;
  } else {
    ownerPid = GetCurrentProcessId();
  }
  UniqueHandle ownerHandle(OpenOwner(ownerPid, !caller.fromControlPipe));

  bool realTaken[proto::kControllerSlots];
  for (int slot = 0; slot < static_cast<int>(proto::kControllerSlots); ++slot) {
    realTaken[slot] = ControllerMonitor::Instance().SlotConnected(slot);
  }
  Json result;
  {
    std::lock_guard<std::mutex> lock(g_mutex);
    if (!g_enabled.load() || g_memory == nullptr) {
      throw HelperError{"padBridgeDisabled", "Enable the pad bridge first."};
    }
    int slot = -1;
    if (requestedSlot >= 0) {
      if (realTaken[requestedSlot] || SlotUsedLocked(requestedSlot)) {
        throw HelperError{"slotInUse", "That XInput slot is already in use."};
      }
      slot = requestedSlot;
    } else {
      for (int candidate = 0; candidate < static_cast<int>(proto::kControllerSlots) && slot < 0; ++candidate) {
        if (!realTaken[candidate] && !SlotUsedLocked(candidate)) slot = candidate;
      }
    }
    if (slot < 0) {
      throw HelperError{"noFreeSlot", "All four XInput slots are in use."};
    }
    proto::BridgedPad& entry = g_memory->slots[slot];
    auto* sequence = reinterpret_cast<volatile LONG*>(&entry.sequence);
    InterlockedIncrement(sequence);
    std::memset(static_cast<void*>(&entry.connected), 0,
                sizeof(proto::BridgedPad) - offsetof(proto::BridgedPad, connected));
    entry.connected = connected ? 1 : 0;
    entry.vendorId = vendorId;
    entry.productId = productId;
    entry.batteryType = BATTERY_TYPE_WIRED;
    entry.batteryLevel = BATTERY_LEVEL_FULL;
    entry.wireless = 0;
    entry.flags = proto::kPadVirtual;
    entry.ownerPid = ownerPid;
    InterlockedIncrement(sequence);

    VirtualPad& pad = g_virtualPads[slot];
    pad.present = true;
    pad.ownerPid = ownerPid;
    pad.ownerHandle = std::move(ownerHandle);
    pad.name = name;
    pad.touchpad = touchpad;
    g_slotOwner[slot] = &pad;
    RefreshHeartbeatLocked();
    result = VirtualPadJsonLocked(slot);
  }
  ControllerMonitor::Instance().MarkChanged();
  return result;
}

Json PadBridge::UpdateVirtualPad(const Json& params, const PadCaller& caller) {
  const int slot = ReadSlotParam(params);
  int64_t number = 0;
  bool hasButtons = false;
  uint16_t buttons = 0;
  bool hasLeftTrigger = false;
  uint8_t leftTrigger = 0;
  bool hasRightTrigger = false;
  uint8_t rightTrigger = 0;
  bool hasLeftX = false, hasLeftY = false, hasRightX = false, hasRightY = false;
  int16_t leftX = 0, leftY = 0, rightX = 0, rightY = 0;
  if (ReadInteger(params, "buttons", number)) {
    if (number < 0 || number > 0xffff) {
      throw HelperError{"invalidParams", "'buttons' must be a 16-bit integer."};
    }
    hasButtons = true;
    buttons = static_cast<uint16_t>(number);
  }
  auto readByte = [&](const char* key, bool& has, uint8_t& value) {
    if (!ReadInteger(params, key, number)) return;
    if (number < 0 || number > 255) {
      throw HelperError{"invalidParams", std::string("'") + key + "' must be 0..255."};
    }
    has = true;
    value = static_cast<uint8_t>(number);
  };
  auto readStick = [&](const char* key, bool& has, int16_t& value) {
    if (!ReadInteger(params, key, number)) return;
    if (number < -32768 || number > 32767) {
      throw HelperError{"invalidParams", std::string("'") + key + "' must be -32768..32767."};
    }
    has = true;
    value = static_cast<int16_t>(number);
  };
  readByte("leftTrigger", hasLeftTrigger, leftTrigger);
  readByte("rightTrigger", hasRightTrigger, rightTrigger);
  readStick("thumbLX", hasLeftX, leftX);
  readStick("thumbLY", hasLeftY, leftY);
  readStick("thumbRX", hasRightX, rightX);
  readStick("thumbRY", hasRightY, rightY);
  bool hasConnected = false;
  bool connected = true;
  if (ReadBool(params, "connected", connected)) hasConnected = true;

  Json result;
  bool connectionChanged = false;
  {
    std::lock_guard<std::mutex> lock(g_mutex);
    if (!g_enabled.load() || g_memory == nullptr) {
      throw HelperError{"padBridgeDisabled", "The pad bridge is not enabled."};
    }
    if (!g_virtualPads[slot].present) {
      throw HelperError{"virtualPadNotFound", "No virtual pad in that XInput slot."};
    }
    CheckOwnerLocked(slot, params, caller);
    proto::BridgedPad& entry = g_memory->slots[slot];
    TouchpadState nextTouchpad = g_virtualPads[slot].touchpad;
    const bool touchpadChanged = ApplyTouchpadParams(params, nextTouchpad);
    const uint16_t newButtons = hasButtons ? buttons : entry.buttons;
    const uint8_t newLeftTrigger = hasLeftTrigger ? leftTrigger : entry.leftTrigger;
    const uint8_t newRightTrigger = hasRightTrigger ? rightTrigger : entry.rightTrigger;
    const int16_t newLeftX = hasLeftX ? leftX : entry.thumbLX;
    const int16_t newLeftY = hasLeftY ? leftY : entry.thumbLY;
    const int16_t newRightX = hasRightX ? rightX : entry.thumbRX;
    const int16_t newRightY = hasRightY ? rightY : entry.thumbRY;
    const bool newConnected = hasConnected ? connected : entry.connected != 0;
    const bool stateChanged = newButtons != entry.buttons ||
                              newLeftTrigger != entry.leftTrigger ||
                              newRightTrigger != entry.rightTrigger ||
                              newLeftX != entry.thumbLX || newLeftY != entry.thumbLY ||
                              newRightX != entry.thumbRX || newRightY != entry.thumbRY ||
                              touchpadChanged;
    connectionChanged = newConnected != (entry.connected != 0);
    if (stateChanged || connectionChanged) {
      auto* sequence = reinterpret_cast<volatile LONG*>(&entry.sequence);
      InterlockedIncrement(sequence);
      entry.connected = newConnected ? 1 : 0;
      entry.buttons = newButtons;
      entry.leftTrigger = newLeftTrigger;
      entry.rightTrigger = newRightTrigger;
      entry.thumbLX = newLeftX;
      entry.thumbLY = newLeftY;
      entry.thumbRX = newRightX;
      entry.thumbRY = newRightY;
      if (stateChanged) entry.packet++;
      InterlockedIncrement(sequence);
    }
    if (touchpadChanged) g_virtualPads[slot].touchpad = nextTouchpad;
    RefreshHeartbeatLocked();
    result = VirtualPadJsonLocked(slot);
  }
  if (connectionChanged) ControllerMonitor::Instance().MarkChanged();
  return result;
}

Json PadBridge::DestroyVirtualPad(const Json& params, const PadCaller& caller) {
  const int slot = ReadSlotParam(params);
  Json result;
  {
    std::lock_guard<std::mutex> lock(g_mutex);
    if (!g_virtualPads[slot].present) {
      throw HelperError{"virtualPadNotFound", "No virtual pad in that XInput slot."};
    }
    CheckOwnerLocked(slot, params, caller);
    ClearSlotLocked(slot);
    g_slotOwner[slot] = nullptr;
    VirtualPad& pad = g_virtualPads[slot];
    pad.ownerHandle.reset();
    pad.present = false;
    pad.ownerPid = 0;
    pad.name.clear();
    pad.touchpad = TouchpadState{};
    RefreshHeartbeatLocked();
    result = Json{{"slot", slot}, {"destroyed", true}};
  }
  ControllerMonitor::Instance().MarkChanged();
  return result;
}

Json PadBridge::ListVirtualPads() {
  std::lock_guard<std::mutex> lock(g_mutex);
  Json pads = Json::array();
  if (g_memory != nullptr) {
    for (int slot = 0; slot < static_cast<int>(proto::kControllerSlots); ++slot) {
      if (g_virtualPads[slot].present) pads.push_back(VirtualPadJsonLocked(slot));
    }
  }
  RefreshHeartbeatLocked();
  return Json{{"virtualPads", pads}};
}

void PadBridge::Shutdown() { SetEnabled(false); }

}  // namespace inputsplit::helper
