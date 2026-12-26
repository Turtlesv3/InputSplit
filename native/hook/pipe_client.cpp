// pipe_client.cpp — the DLL's only thread: talks to the helper and enforces the fail-safe.
//
// Lifecycle:
//   1. Connect to \\.\pipe\InputSplit.Hook.<our pid> (the helper created it before
//      injecting us), checking that the pipe server is inputsplit-helper.exe. Give up
//      after a few seconds.
//   2. Send HELLO, then loop: handle commands and heartbeats from the helper, re-scan
//      windows and send STATUS (plus queued log lines) about once per second.
//   3. If the pipe breaks for ANY reason (helper exited, crashed, was killed) or the
//      helper stops sending messages (hung), disable every feature immediately and end
//      the thread. The game is back to normal.
//
// Overlapped (asynchronous) I/O is used because a plain blocking ReadFile would also block
// our own WriteFile calls on the same handle.
#include "pipe_client.h"

#include <condition_variable>
#include <cstdio>
#include <cstring>
#include <mutex>

#include "../common/hook_protocol.h"
#include "../common/version.h"
#include "product_config.h"
#include "controller.h"
#include "hook_state.h"
#include "log.h"
#include "modules.h"

namespace inputsplit::hook {
namespace {

// One worker at a time. A helper restart injects again while the old worker may still be
// winding down, so StartWorker() signals the old worker, waits for its fail-safe (DisableAll)
// to finish, and only then starts the replacement.
std::mutex g_workerMutex;
std::condition_variable g_workerExited;
bool g_workerActive = false;
std::atomic<bool> g_workerStopping{false};
HANDLE g_stopEvent = nullptr;  // auto-reset; set by StartWorker to end the running worker
constexpr ULONGLONG kHelperTimeoutMs = proto::kHelperHeartbeatIntervalMs * 5;

bool IsExpectedPipeServer(HANDLE pipe) {
  ULONG serverPid = 0;
  if (!GetNamedPipeServerProcessId(pipe, &serverPid)) {
    Log(LogLevel::Warn, "Could not identify the pipe server (error %lu)", GetLastError());
    return false;
  }
  HANDLE server = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, serverPid);
  if (server == nullptr) {
    DWORD error = GetLastError();
    if (error == ERROR_ACCESS_DENIED) {
      // An elevated helper cannot be queried from a non-elevated game process.
      Log(LogLevel::Warn, "Pipe server process %lu cannot be inspected; accepting", serverPid);
      return true;
    }
    Log(LogLevel::Error, "Could not open pipe server process %lu (error %lu)", serverPid, error);
    return false;
  }
  wchar_t image[MAX_PATH];
  DWORD length = MAX_PATH;
  BOOL ok = QueryFullProcessImageNameW(server, 0, image, &length);
  DWORD error = GetLastError();
  CloseHandle(server);
  if (!ok) {
    Log(LogLevel::Warn, "Could not read the pipe server image (error %lu)", error);
    return false;
  }
  const wchar_t* base = image;
  for (const wchar_t* p = image; *p != L'\0'; ++p) {
    if (*p == L'\\' || *p == L'/') base = p + 1;
  }
  if (CompareStringOrdinal(base, -1, INPUTSPLIT_HELPER_EXE_NAME, -1, TRUE) == CSTR_EQUAL) return true;
  Log(LogLevel::Error, "Pipe server is not %ls (it is %ls)", INPUTSPLIT_HELPER_EXE_NAME, base);
  return false;
}

class Pipe {
 public:
  ~Pipe() {
    if (handle_ != INVALID_HANDLE_VALUE) {
      if (readPending_) {
        // The OVERLAPPED structure must stay valid until the cancelled read completes.
        CancelIo(handle_);
        DWORD ignored = 0;
        GetOverlappedResult(handle_, &readOverlapped_, &ignored, TRUE);
      }
      CloseHandle(handle_);
    }
    if (readEvent_ != nullptr) CloseHandle(readEvent_);
    if (writeEvent_ != nullptr) CloseHandle(writeEvent_);
  }

  bool Connect(const wchar_t* name, DWORD timeoutMs) {
    readEvent_ = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    writeEvent_ = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    if (readEvent_ == nullptr || writeEvent_ == nullptr) return false;
    const ULONGLONG deadline = GetTickCount64() + timeoutMs;
    while (GetTickCount64() < deadline && !g_workerStopping.load()) {
      handle_ = CreateFileW(name, GENERIC_READ | GENERIC_WRITE, 0, nullptr, OPEN_EXISTING,
                            FILE_FLAG_OVERLAPPED, nullptr);
      if (handle_ != INVALID_HANDLE_VALUE) {
        if (!IsExpectedPipeServer(handle_)) {
          CloseHandle(handle_);
          handle_ = INVALID_HANDLE_VALUE;
          return false;
        }
        DWORD mode = PIPE_READMODE_MESSAGE;
        if (!SetNamedPipeHandleState(handle_, &mode, nullptr, nullptr)) {
          CloseHandle(handle_);
          handle_ = INVALID_HANDLE_VALUE;
          continue;
        }
        return true;
      }
      if (GetLastError() == ERROR_PIPE_BUSY) {
        WaitNamedPipeW(name, 250);
      } else {
        Sleep(100);
      }
    }
    return false;
  }

  bool Write(const void* data, DWORD size) {
    OVERLAPPED overlapped{};
    overlapped.hEvent = writeEvent_;
    ResetEvent(writeEvent_);
    DWORD written = 0;
    if (!WriteFile(handle_, data, size, &written, &overlapped)) {
      if (GetLastError() != ERROR_IO_PENDING) return false;
      if (WaitForSingleObject(writeEvent_, 2000) != WAIT_OBJECT_0) {
        CancelIoEx(handle_, &overlapped);
        DWORD ignored = 0;
        GetOverlappedResult(handle_, &overlapped, &ignored, TRUE);
        return false;
      }
      if (!GetOverlappedResult(handle_, &overlapped, &written, FALSE)) return false;
    }
    return written == size;
  }

  // Starts an asynchronous read into `buffer_`. Returns false if the pipe is broken.
  bool BeginRead() {
    ZeroMemory(&readOverlapped_, sizeof(readOverlapped_));
    readOverlapped_.hEvent = readEvent_;
    ResetEvent(readEvent_);
    if (!ReadFile(handle_, buffer_, sizeof(buffer_), nullptr, &readOverlapped_)) {
      DWORD error = GetLastError();
      if (error != ERROR_IO_PENDING) return false;
    }
    readPending_ = true;  // completed synchronously or not, the event is signalled
    return true;
  }

  // After the read event fired: returns the number of bytes, or 0 if the pipe broke.
  DWORD FinishRead() {
    DWORD bytes = 0;
    readPending_ = false;
    if (!GetOverlappedResult(handle_, &readOverlapped_, &bytes, FALSE)) return 0;
    return bytes;
  }

  HANDLE readEvent() const { return readEvent_; }
  const uint8_t* buffer() const { return buffer_; }

 private:
  HANDLE handle_ = INVALID_HANDLE_VALUE;
  HANDLE readEvent_ = nullptr;
  HANDLE writeEvent_ = nullptr;
  OVERLAPPED readOverlapped_{};
  bool readPending_ = false;
  alignas(8) uint8_t buffer_[proto::kMaxMessageSize]{};
};

bool SendStatusAndLogs(Pipe& pipe) {
  LogEntry entry;
  while (PopLog(entry)) {
    auto message = proto::MakeMessage<proto::LogMessage>(proto::MessageType::Log);
    message.level = static_cast<uint32_t>(entry.level);
    snprintf(message.text, sizeof(message.text), "%s", entry.text);
    if (!pipe.Write(&message, sizeof(message))) return false;
  }
  auto status = BuildStatus();
  return pipe.Write(&status, sizeof(status));
}

// Returns false if the session should end.
bool HandleMessage(Pipe& pipe, uint16_t type, const uint8_t* data, DWORD bytes) {
  switch (static_cast<proto::MessageType>(type)) {
    case proto::MessageType::Configure: {
      proto::ConfigureMessage message;
      memcpy(&message, data, sizeof(message));
      ApplyConfiguration(message.features, message.xinputSlot,
                         reinterpret_cast<HWND>(static_cast<uintptr_t>(message.gameWindow)));
      return SendStatusAndLogs(pipe);
    }
    case proto::MessageType::Disable:
      DisableAll();
      return SendStatusAndLogs(pipe);
    case proto::MessageType::FrameStats: {
      proto::FrameStatsMessage message;
      memcpy(&message, data, sizeof(message));
      SetFrameStats(message.enabled != 0);
      return SendStatusAndLogs(pipe);
    }
    case proto::MessageType::Tuning: {
      proto::TuningMessage message;
      memcpy(&message, data, sizeof(message));
      SetTuning(message);
      return SendStatusAndLogs(pipe);
    }
    case proto::MessageType::Heartbeat:
      return true;
    default:
      Log(LogLevel::Warn, "Ignoring an invalid message (%lu bytes)", bytes);
      return true;
  }
}

DWORD WINAPI Worker(LPVOID) {
  wchar_t name[96];
  swprintf(name, 96, L"%ls%lu", proto::kPipePrefix, GetCurrentProcessId());

  {
    Pipe pipe;
    if (!pipe.Connect(name, proto::kPadBridgeStaleMs)) {
      Log(LogLevel::Error, "Could not connect to the InputSplit helper");
    } else {
      auto hello = proto::MakeMessage<proto::HelloMessage>(proto::MessageType::Hello);
      hello.pid = GetCurrentProcessId();
      hello.architectureBits = sizeof(void*) * 8;
      hello.detectedApis = ApisAtAttach();
      hello.dllBuildId = INPUTSPLIT_BUILD_ID;
      bool connected = pipe.Write(&hello, sizeof(hello)) && pipe.BeginRead();
      ULONGLONG lastHelperMessage = GetTickCount64();
      ULONGLONG nextStatusAt = GetTickCount64() + 1000;

      while (connected && !g_workerStopping.load()) {
        ULONGLONG now = GetTickCount64();
        DWORD waitMs = now >= nextStatusAt ? 0 : static_cast<DWORD>(nextStatusAt - now);
        HANDLE waits[] = {pipe.readEvent(), g_stopEvent};
        DWORD wait = WaitForMultipleObjects(2, waits, FALSE, waitMs);
        if (wait == WAIT_OBJECT_0) {
          DWORD bytes = pipe.FinishRead();
          if (bytes == 0) {
            connected = false;
            break;
          }
          uint16_t type = proto::ValidateMessage(pipe.buffer(), bytes);
          if (type != 0) lastHelperMessage = GetTickCount64();
          if (!HandleMessage(pipe, type, pipe.buffer(), bytes) || !pipe.BeginRead()) {
            connected = false;
            break;
          }
          if (type != 0 && type != static_cast<uint16_t>(proto::MessageType::Heartbeat)) {
            nextStatusAt = GetTickCount64() + 1000;  // a command already sent a STATUS reply
          }
        } else if (wait == WAIT_TIMEOUT) {
          now = GetTickCount64();
          if (now - lastHelperMessage >= kHelperTimeoutMs) {
            Log(LogLevel::Error, "Helper stopped responding (heartbeat timeout)");
            break;
          }
          if (now >= nextStatusAt) {
            Tick();
            if (!SendStatusAndLogs(pipe)) {
              connected = false;
              break;
            }
            nextStatusAt = GetTickCount64() + 1000;
          }
        } else {
          connected = false;
        }
      }
    }
  }  // pipe closed here

  // Fail-safe: whatever happened to the helper, the game goes back to normal.
  DisableAll();
  OutputDebugStringA("[InputSplitHook] Helper connection closed; all features disabled\n");
  {
    std::lock_guard<std::mutex> lock(g_workerMutex);
    g_workerActive = false;
  }
  g_workerExited.notify_all();
  return 0;
}

}  // namespace

bool StartWorker() {
  std::unique_lock<std::mutex> lock(g_workerMutex);
  if (g_workerActive) {
    // A helper restart re-attaches while the old worker may still be running: end it and
    // wait until its fail-safe has finished, so the replacement is never skipped.
    g_workerStopping.store(true);
    if (g_stopEvent != nullptr) SetEvent(g_stopEvent);
    g_workerExited.wait(lock, [] { return !g_workerActive; });
  }
  if (g_stopEvent == nullptr) {
    g_stopEvent = CreateEventW(nullptr, FALSE, FALSE, nullptr);
    if (g_stopEvent == nullptr) return false;
  }
  ResetEvent(g_stopEvent);
  g_workerStopping.store(false);
  g_workerActive = true;
  static bool snapshotTaken = false;  // later attaches would see our own pre-loaded XInput
  if (!snapshotTaken) {
    SnapshotApisAtAttach();
    snapshotTaken = true;
  }
  HANDLE thread = CreateThread(nullptr, 0, &Worker, nullptr, 0, nullptr);
  if (thread == nullptr) {
    g_workerActive = false;
    g_workerExited.notify_all();
    return false;
  }
  CloseHandle(thread);
  return true;
}

}  // namespace inputsplit::hook
