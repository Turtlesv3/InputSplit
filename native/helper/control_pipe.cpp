#include "control_pipe.h"

#include <windows.h>
#include <sddl.h>

#include <algorithm>
#include <atomic>
#include <mutex>
#include <string>
#include <thread>
#include <utility>
#include <vector>

#include "util.h"
#include "../common/sddl.h"

namespace inputsplit::helper {
namespace {

constexpr wchar_t kControlPipeName[] = L"\\\\.\\pipe\\InputSplit.Control";
constexpr DWORD kPipeBufferSize = 64 * 1024;
constexpr size_t kMaxLineBytes = 1 << 20;  // longest accepted request line (1 MiB)
constexpr int kMaxClients = 16;            // concurrent control-pipe connections

// Security descriptor allowing only the current user and SYSTEM to open the pipe.
class PipeSecurity {
 public:
  PipeSecurity() {
    HANDLE token = nullptr;
    if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &token)) return;
    DWORD size = 0;
    GetTokenInformation(token, TokenUser, nullptr, 0, &size);
    std::vector<BYTE> buffer(size);
    if (GetTokenInformation(token, TokenUser, buffer.data(), size, &size)) {
      LPWSTR sidString = nullptr;
      auto* user = reinterpret_cast<TOKEN_USER*>(buffer.data());
      if (ConvertSidToStringSidW(user->User.Sid, &sidString)) {
        std::wstring sddl = inputsplit::UserOnlySddl(sidString);
        LocalFree(sidString);
        ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl.c_str(), SDDL_REVISION_1,
                                                             &descriptor_, nullptr);
      }
    }
    CloseHandle(token);
  }
  ~PipeSecurity() {
    if (descriptor_ != nullptr) LocalFree(descriptor_);
  }
  SECURITY_ATTRIBUTES* attributes() {
    if (descriptor_ == nullptr) return nullptr;  // falls back to the default descriptor
    attributes_ = {sizeof(SECURITY_ATTRIBUTES), descriptor_, FALSE};
    return &attributes_;
  }

 private:
  PSECURITY_DESCRIPTOR descriptor_ = nullptr;
  SECURITY_ATTRIBUTES attributes_{};
};

std::mutex g_mutex;
ControlMethodHandler g_handler;
HANDLE g_stopEvent = nullptr;
std::thread g_acceptThread;
std::atomic<int> g_activeClients{0};
std::atomic<bool> g_running{false};

std::string DumpLine(const Json& value) {
  std::string line = value.dump(-1, ' ', false, Json::error_handler_t::replace);
  line.push_back('\n');
  return line;
}

bool WriteLineToPipe(HANDLE pipe, const std::string& line, HANDLE stopEvent) {
  size_t offset = 0;
  while (offset < line.size()) {
    if (WaitForSingleObject(stopEvent, 0) == WAIT_OBJECT_0) return false;
    UniqueHandle event(CreateEventW(nullptr, TRUE, FALSE, nullptr));
    if (!event.valid()) return false;
    OVERLAPPED overlapped{};
    overlapped.hEvent = event.get();
    const DWORD chunk =
        static_cast<DWORD>((std::min)(line.size() - offset, static_cast<size_t>(kPipeBufferSize)));
    DWORD written = 0;
    BOOL ok = WriteFile(pipe, line.data() + offset, chunk, &written, &overlapped);
    if (!ok) {
      DWORD error = GetLastError();
      if (error != ERROR_IO_PENDING) return false;
      HANDLE waits[2] = {event.get(), stopEvent};
      DWORD wait = WaitForMultipleObjects(2, waits, FALSE, 10000);
      if (wait != WAIT_OBJECT_0) {
        CancelIoEx(pipe, &overlapped);
        WaitForSingleObject(event.get(), 100);
        return false;
      }
      if (!GetOverlappedResult(pipe, &overlapped, &written, FALSE)) return false;
    }
    if (written == 0) return false;
    offset += written;
  }
  return true;
}

void ServeClient(HANDLE pipe, uint32_t clientPid) {
  std::string pending;
  std::vector<char> buffer(kPipeBufferSize);
  while (WaitForSingleObject(g_stopEvent, 0) != WAIT_OBJECT_0) {
    UniqueHandle event(CreateEventW(nullptr, TRUE, FALSE, nullptr));
    if (!event.valid()) break;
    OVERLAPPED overlapped{};
    overlapped.hEvent = event.get();
    DWORD bytes = 0;
    BOOL ok = ReadFile(pipe, buffer.data(), static_cast<DWORD>(buffer.size()), &bytes,
                       &overlapped);
    if (!ok) {  // ReadFile failed (not pending): the client closed the pipe or the handle broke
      DWORD error = GetLastError();
      if (error != ERROR_IO_PENDING) break;
      HANDLE waits[2] = {event.get(), g_stopEvent};
      DWORD wait = WaitForMultipleObjects(2, waits, FALSE, INFINITE);
      if (wait != WAIT_OBJECT_0) {
        CancelIoEx(pipe, &overlapped);
        break;
      }
      if (!GetOverlappedResult(pipe, &overlapped, &bytes, FALSE)) {
        if (GetLastError() != ERROR_MORE_DATA) break;
      }
    }
    if (bytes == 0) break;
    if (WaitForSingleObject(g_stopEvent, 0) == WAIT_OBJECT_0) break;
    pending.append(buffer.data(), bytes);
    size_t newline = std::string::npos;
    while ((newline = pending.find('\n')) != std::string::npos) {
      std::string line = pending.substr(0, newline);
      pending.erase(0, newline + 1);
      if (!line.empty() && line.back() == '\r') line.pop_back();
      if (line.empty()) continue;
      Json request = Json::parse(line, nullptr, false);
      Json response;
      if (request.is_discarded() || !request.is_object() || !request.contains("method") ||
          !request["method"].is_string()) {
        response = Json{{"id", nullptr},
                        {"error",
                         {{"code", "invalidRequest"}, {"message", "Malformed request line."}}}};
      } else {
        Json id = request.value("id", Json(nullptr));
        const std::string method = request["method"].get<std::string>();
        Json params = request.value("params", Json::object());
        if (params.is_null()) params = Json::object();
        try {
          if (!params.is_object()) {
            throw HelperError{"invalidParams", "'params' must be an object."};
          }
          ControlMethodHandler handler;
          {
            std::lock_guard<std::mutex> lock(g_mutex);
            handler = g_handler;
          }
          if (!handler) {
            throw HelperError{"helperShuttingDown", "The helper is shutting down."};
          }
          PadCaller caller;
          caller.fromControlPipe = true;
          caller.callerPid = clientPid;
          Json result = handler(method, params, caller);
          response = Json{{"id", id}, {"result", result}};
        } catch (const HelperError& error) {
          response = Json{
              {"id", id},
              {"error", {{"code", error.code}, {"message", error.message}}}};
        } catch (const Json::exception& error) {
          response = Json{
              {"id", id},
              {"error", {{"code", "invalidParams"}, {"message", error.what()}}}};
        } catch (const std::exception& error) {
          response = Json{
              {"id", id},
              {"error", {{"code", "internalError"}, {"message", error.what()}}}};
        }
      }
      if (!WriteLineToPipe(pipe, DumpLine(response), g_stopEvent)) return;
    }
    if (pending.size() > kMaxLineBytes) {
      Json response = Json{
          {"id", nullptr},
          {"error",
           {{"code", "invalidRequest"}, {"message", "Request line is too long."}}}};
      WriteLineToPipe(pipe, DumpLine(response), g_stopEvent);
      return;
    }
  }
}

void AcceptLoop() {
  PipeSecurity security;
  while (g_running.load()) {
    HANDLE pipe = CreateNamedPipeW(
        kControlPipeName, PIPE_ACCESS_DUPLEX | FILE_FLAG_OVERLAPPED,
        PIPE_TYPE_MESSAGE | PIPE_READMODE_MESSAGE | PIPE_WAIT | PIPE_REJECT_REMOTE_CLIENTS,
        PIPE_UNLIMITED_INSTANCES, kPipeBufferSize, kPipeBufferSize, 0, security.attributes());
    if (pipe == INVALID_HANDLE_VALUE) {
      if (WaitForSingleObject(g_stopEvent, 200) == WAIT_OBJECT_0) break;
      static bool logged = false;
      if (!logged) {
        logged = true;
        LogEvent("warn", "Pad bridge control pipe could not be created (Windows error " +
                             std::to_string(GetLastError()) + ")");
      }
      continue;
    }
    UniqueHandle connectEvent(CreateEventW(nullptr, TRUE, FALSE, nullptr));
    if (!connectEvent.valid()) {
      CloseHandle(pipe);
      continue;
    }
    OVERLAPPED overlapped{};
    overlapped.hEvent = connectEvent.get();
    BOOL ok = ConnectNamedPipe(pipe, &overlapped);
    bool connected = false;
    if (ok) {
      connected = true;
    } else {
      DWORD error = GetLastError();
      if (error == ERROR_PIPE_CONNECTED) {
        connected = true;
      } else if (error == ERROR_IO_PENDING) {
        HANDLE waits[2] = {connectEvent.get(), g_stopEvent};
        DWORD wait = WaitForMultipleObjects(2, waits, FALSE, INFINITE);
        if (wait == WAIT_OBJECT_0) {
          DWORD bytes = 0;
          connected = GetOverlappedResult(pipe, &overlapped, &bytes, FALSE) != FALSE;
        } else {
          CancelIoEx(pipe, &overlapped);
          DWORD bytes = 0;
          GetOverlappedResult(pipe, &overlapped, &bytes, TRUE);
        }
      }
    }
    if (!connected || !g_running.load()) {
      CloseHandle(pipe);
      if (!g_running.load()) break;
      continue;
    }
    if (g_activeClients.load() >= kMaxClients) {
      // Same-user connections are capped so a burst of clients cannot spawn unlimited threads.
      CloseHandle(pipe);
      continue;
    }
    DWORD clientPid = 0;
    GetNamedPipeClientProcessId(pipe, &clientPid);
    ++g_activeClients;
    std::thread([pipe, clientPid] {
      ServeClient(pipe, static_cast<uint32_t>(clientPid));
      FlushFileBuffers(pipe);
      DisconnectNamedPipe(pipe);
      CloseHandle(pipe);
      --g_activeClients;
    }).detach();
  }
}

}  // namespace

bool StartControlPipe(ControlMethodHandler handler) {
  std::lock_guard<std::mutex> lock(g_mutex);
  if (g_running.load()) {
    g_handler = std::move(handler);
    return true;
  }
  g_handler = std::move(handler);
  if (g_stopEvent == nullptr) {
    g_stopEvent = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    if (g_stopEvent == nullptr) return false;
  }
  ResetEvent(g_stopEvent);
  g_running.store(true);
  g_acceptThread = std::thread(AcceptLoop);
  return true;
}

void StopControlPipe() {
  bool stopping = false;
  {
    std::lock_guard<std::mutex> lock(g_mutex);
    stopping = g_running.exchange(false);
    if (g_stopEvent != nullptr) SetEvent(g_stopEvent);
  }
  if (g_acceptThread.joinable()) g_acceptThread.join();
  if (stopping) {
    for (int i = 0; i < 100 && g_activeClients.load() > 0; ++i) Sleep(10);
  }
  std::lock_guard<std::mutex> lock(g_mutex);
  g_handler = nullptr;
  if (g_activeClients.load() == 0 && g_stopEvent != nullptr) {
    CloseHandle(g_stopEvent);
    g_stopEvent = nullptr;
  }
}

}  // namespace inputsplit::helper
