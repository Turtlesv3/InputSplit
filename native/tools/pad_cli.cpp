// inputsplit-pad.exe - command-line client for InputSplit's local control pipe
// (\\.\pipe\InputSplit.Control). It lets a script or an agent add a virtual XInput
// controller to its own process, feed it state, watch vibration requests and remove it.
//
// Virtual pads live in the helper's pad bridge and are visible to games that InputSplit
// isolates; they never create a system device. Every pad has an owner process: it is
// released automatically when that process exits. Use --owner-pid or INPUTSPLIT_PAD_OWNER_PID
// with a long-lived process (agent host, shell, node, ...) when separate one-shot commands
// should share one pad; `feed` defaults to owning the pad itself while it runs.
#include <windows.h>

#include <fcntl.h>
#include <io.h>
#include <tlhelp32.h>

#include <algorithm>
#include <cctype>
#include <cerrno>
#include <chrono>
#include <condition_variable>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cwchar>
#include <deque>
#include <iostream>
#include <memory>
#include <mutex>
#include <optional>
#include <string>
#include <thread>
#include <utility>
#include <vector>

#include <nlohmann/json.hpp>

namespace {

using Json = nlohmann::json;

constexpr wchar_t kControlPipeName[] = L"\\\\.\\pipe\\InputSplit.Control";
constexpr wchar_t kOwnerEnv[] = L"INPUTSPLIT_PAD_OWNER_PID";

struct CliError {
  std::string code;
  std::string message;
};

[[noreturn]] void Fail(const std::string& code, const std::string& message) {
  throw CliError{code, message};
}

std::string ToUtf8(const std::wstring& text) {
  if (text.empty()) return {};
  const int size = WideCharToMultiByte(CP_UTF8, 0, text.data(), static_cast<int>(text.size()),
                                       nullptr, 0, nullptr, nullptr);
  if (size <= 0) return {};
  std::string out(static_cast<size_t>(size), '\0');
  WideCharToMultiByte(CP_UTF8, 0, text.data(), static_cast<int>(text.size()), out.data(), size,
                      nullptr, nullptr);
  return out;
}

std::wstring ToWide(const std::string& text) {
  if (text.empty()) return {};
  const int size = MultiByteToWideChar(CP_UTF8, 0, text.data(), static_cast<int>(text.size()),
                                       nullptr, 0);
  if (size <= 0) return {};
  std::wstring out(static_cast<size_t>(size), L'\0');
  MultiByteToWideChar(CP_UTF8, 0, text.data(), static_cast<int>(text.size()), out.data(), size);
  return out;
}

void WriteJsonLine(FILE* stream, const Json& value) {
  const std::string line = value.dump(-1, ' ', false, Json::error_handler_t::replace) + "\n";
  std::fwrite(line.data(), 1, line.size(), stream);
  std::fflush(stream);
}

bool ParseInteger(const std::string& text, long long minValue, long long maxValue,
                  long long& out) {
  if (text.empty()) return false;
  wchar_t* end = nullptr;
  errno = 0;
  const std::wstring wide = ToWide(text);
  const long long value = std::wcstoll(wide.c_str(), &end, 0);
  if (errno != 0 || end == wide.c_str() || *end != L'\0') return false;
  if (value < minValue || value > maxValue) return false;
  out = value;
  return true;
}

bool ParseBool(const std::string& text, bool& out) {
  std::string lower;
  lower.reserve(text.size());
  for (char c : text) {
    lower.push_back(static_cast<char>(std::tolower(static_cast<unsigned char>(c))));
  }
  if (lower == "1" || lower == "true" || lower == "on" || lower == "yes") {
    out = true;
    return true;
  }
  if (lower == "0" || lower == "false" || lower == "off" || lower == "no") {
    out = false;
    return true;
  }
  return false;
}

// ---- control pipe client -------------------------------------------------------------

class PipeClient {
 public:
  PipeClient() = default;
  ~PipeClient() { Close(); }
  PipeClient(const PipeClient&) = delete;
  PipeClient& operator=(const PipeClient&) = delete;

  void Close() {
    if (pipe_ != INVALID_HANDLE_VALUE) {
      CloseHandle(pipe_);
      pipe_ = INVALID_HANDLE_VALUE;
    }
  }

  Json Request(const std::string& method, const Json& params) {
    std::string failure;
    for (int attempt = 0; attempt < 2; ++attempt) {
      if (pipe_ == INVALID_HANDLE_VALUE && !Connect(failure)) {
        if (attempt == 0) continue;  // Connect already waited for the pipe; do not loop
        throw CliError{"helperUnavailable", failure};
      }
      const int id = ++nextId_;
      const std::string line =
          Json{{"id", id}, {"method", method}, {"params", params}}.dump() + "\n";
      DWORD written = 0;
      if (!WriteFile(pipe_, line.data(), static_cast<DWORD>(line.size()), &written, nullptr) ||
          written != line.size()) {
        failure = "Could not write to the InputSplit helper control pipe (Windows error " +
                  std::to_string(GetLastError()) + ").";
        Close();
        continue;
      }
      std::string responseLine;
      if (!ReadLine(responseLine)) {
        failure = "The InputSplit helper closed the control pipe.";
        Close();
        continue;
      }
      Json response = Json::parse(responseLine, nullptr, false);
      if (response.is_discarded() || !response.is_object()) {
        Fail("protocolError", "The InputSplit helper sent an unreadable control response.");
      }
      if (response.contains("error") && response["error"].is_object()) {
        const Json& error = response["error"];
        throw CliError{error.value("code", "helperError"),
                       error.value("message", std::string("The helper refused the request."))};
      }
      if (!response.contains("id") || response["id"] != id || !response.contains("result")) {
        Fail("protocolError", "The InputSplit helper sent a mismatched control response.");
      }
      return response["result"];
    }
    throw CliError{"helperUnavailable",
                   failure.empty() ? "The InputSplit helper is not available." : failure};
  }

 private:
  bool Connect(std::string& failure) {
    for (int attempt = 0; attempt < 2; ++attempt) {
      HANDLE pipe = CreateFileW(kControlPipeName, GENERIC_READ | GENERIC_WRITE, 0, nullptr,
                                OPEN_EXISTING, 0, nullptr);
      if (pipe != INVALID_HANDLE_VALUE) {
        pipe_ = pipe;
        return true;
      }
      const DWORD error = GetLastError();
      if (error == ERROR_PIPE_BUSY && attempt == 0) {
        WaitNamedPipeW(kControlPipeName, 2000);
        continue;
      }
      failure = error == ERROR_FILE_NOT_FOUND
                    ? "The InputSplit helper is not running (its control pipe was not found)."
                    : "Could not open the InputSplit helper control pipe (Windows error " +
                          std::to_string(error) + ").";
      return false;
    }
    return false;
  }

  bool ReadLine(std::string& line) {
    std::vector<char> buffer(64 * 1024);
    for (;;) {
      DWORD bytes = 0;
      const BOOL ok = ReadFile(pipe_, buffer.data(), static_cast<DWORD>(buffer.size()), &bytes,
                               nullptr);
      if (!ok) {
        const DWORD error = GetLastError();
        if (error == ERROR_MORE_DATA) {
          line.append(buffer.data(), bytes);
          const size_t newline = line.find('\n');
          if (newline != std::string::npos) {
            line.resize(newline);
            if (!line.empty() && line.back() == '\r') line.pop_back();
            return true;
          }
          continue;
        }
        return false;
      }
      if (bytes == 0) return false;
      line.append(buffer.data(), bytes);
      const size_t newline = line.find('\n');
      if (newline != std::string::npos) {
        line.resize(newline);
        if (!line.empty() && line.back() == '\r') line.pop_back();
        return true;
      }
      const size_t cr = line.find('\r');
      if (cr != std::string::npos) {
        line.resize(cr);
        return true;
      }
      // A message-mode pipe returns one complete response per ReadFile; without a newline
      // treat the whole message as the line.
      if (bytes > 0) return true;
    }
  }

  HANDLE pipe_ = INVALID_HANDLE_VALUE;
  int nextId_ = 0;
};

// ---- owner process resolution --------------------------------------------------------

uint32_t ParsePidText(const std::string& text, const char* what) {
  long long value = 0;
  if (!ParseInteger(text, 1, 0xFFFFFFFFll, value)) {
    Fail("invalidArgs", std::string(what) + " must be a positive process id.");
  }
  return static_cast<uint32_t>(value);
}

std::optional<uint32_t> OwnerFromEnvironment() {
  wchar_t buffer[64] = {};
  const DWORD length = GetEnvironmentVariableW(kOwnerEnv, buffer, 64);
  if (length == 0 || length >= 64) return std::nullopt;
  long long value = 0;
  if (!ParseInteger(ToUtf8(buffer), 1, 0xFFFFFFFFll, value)) return std::nullopt;
  return static_cast<uint32_t>(value);
}

uint32_t ParentProcessId() {
  HANDLE snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
  if (snapshot == INVALID_HANDLE_VALUE) return 0;
  PROCESSENTRY32W entry{};
  entry.dwSize = sizeof(entry);
  const DWORD self = GetCurrentProcessId();
  uint32_t parent = 0;
  if (Process32FirstW(snapshot, &entry)) {
    do {
      if (entry.th32ProcessID == self) {
        parent = entry.th32ParentProcessID;
        break;
      }
    } while (Process32NextW(snapshot, &entry));
  }
  CloseHandle(snapshot);
  return parent;
}

// The owner is the process that keeps the pad alive: when it exits the helper releases the
// pad. An explicit --owner-pid wins, then INPUTSPLIT_PAD_OWNER_PID, then (for `feed`) this
// process itself and for one-shot commands the parent process.
uint32_t ResolveOwner(const std::optional<uint32_t>& flag, bool ownProcessDefault) {
  if (flag.has_value()) return *flag;
  if (const auto env = OwnerFromEnvironment()) return *env;
  if (ownProcessDefault) return GetCurrentProcessId();
  const uint32_t parent = ParentProcessId();
  if (parent == 0 || parent == GetCurrentProcessId()) {
    Fail("ownerRequired",
         "Could not resolve the parent process for owner tracking; pass --owner-pid <pid> or "
         "set INPUTSPLIT_PAD_OWNER_PID.");
  }
  return parent;
}

// ---- command line --------------------------------------------------------------------

struct CommandLine {
  std::string command;
  std::vector<std::pair<std::string, std::string>> options;
  std::vector<std::string> flags;

  bool HasFlag(const std::string& name) const {
    return std::find(flags.begin(), flags.end(), name) != flags.end();
  }
  std::optional<std::string> Value(const std::string& name) const {
    for (auto it = options.rbegin(); it != options.rend(); ++it) {
      if (it->first == name) return it->second;
    }
    return std::nullopt;
  }
  std::string String(const std::string& name, const std::string& fallback = "") const {
    return Value(name).value_or(fallback);
  }
  long long Integer(const std::string& name, long long minValue, long long maxValue,
                    std::optional<long long> fallback = std::nullopt) const {
    const auto value = Value(name);
    if (!value.has_value()) {
      if (fallback.has_value()) return *fallback;
      Fail("invalidArgs", "Missing --" + name + ".");
    }
    long long parsed = 0;
    if (!ParseInteger(*value, minValue, maxValue, parsed)) {
      Fail("invalidArgs", "--" + name + " is out of range or not an integer.");
    }
    return parsed;
  }
  bool Bool(const std::string& name, bool fallback) const {
    const auto value = Value(name);
    if (!value.has_value()) return fallback;
    bool parsed = false;
    if (!ParseBool(*value, parsed)) {
      Fail("invalidArgs", "--" + name + " must be true or false.");
    }
    return parsed;
  }
  std::optional<uint32_t> OwnerPid() const {
    const auto value = Value("owner-pid");
    if (!value.has_value()) return std::nullopt;
    return ParsePidText(*value, "--owner-pid");
  }
};

constexpr const char* kUsage =
    "inputsplit-pad - add and control virtual controllers in InputSplit\n"
    "\n"
    "Usage:\n"
    "  inputsplit-pad list\n"
    "  inputsplit-pad create [--slot N] [--name NAME] [--vendor-id N] [--product-id N]\n"
    "                        [--connected BOOL] [--touch-click BOOL] [--touch-width N]\n"
    "                        [--touch-height N] [--touch-x N] [--touch-y N]\n"
    "                        [--touch2-x N] [--touch2-y N] [--owner-pid PID]\n"
    "  inputsplit-pad update --slot N [--buttons N] [--left-trigger N] [--right-trigger N]\n"
    "                        [--lx N] [--ly N] [--rx N] [--ry N] [--connected BOOL]\n"
    "                        [--touch-click BOOL] [--touch-x N] [--touch-y N]\n"
    "                        [--touch-active BOOL] [--touch-id N] [--touch2-x N]\n"
    "                        [--touch2-y N] [--touch2-active BOOL] [--touch2-id N]\n"
    "                        [--touch-width N] [--touch-height N] [--owner-pid PID]\n"
    "  inputsplit-pad feed --slot N [--create] [--rumble] [--owner-pid PID]\n"
    "                        [--interval-ms N]\n"
    "  inputsplit-pad rumble --slot N [--follow] [--interval-ms N]\n"
    "  inputsplit-pad destroy --slot N [--owner-pid PID]\n"
    "  inputsplit-pad --help\n"
    "\n"
    "Pad state (update, feed): buttons is the XInput button bitmask (decimal or 0x hex),\n"
    "triggers are 0..255, stick axes are -32768..32767. `feed` reads one JSON state object\n"
    "per line from stdin and applies it until stdin closes; `rumble` prints the latest\n"
    "vibration request(s) the game sent to the pad.\n"
    "\n"
    "Touchpad (PlayStation controllers and virtual pads): --touch-x/--touch-y place contact\n"
    "1 at 0..4095 (placing it makes it active; --touch-active/--touch-id override), and\n"
    "--touch2-x/--touch2-y/--touch2-active/--touch2-id do the same for contact 2.\n"
    "--touch-click BOOL presses the touchpad; --touch-width/--touch-height N set its\n"
    "surface size (virtual pads default to 1920x1080). `feed` lines take\n"
    "\"touchpad\":{\"click\":bool,\"contacts\":[{\"id\":0,\"active\":true,\"x\":960,\"y\":540}]}.\n"
    "\n"
    "Ownership: a virtual pad lives while its owner process lives. `create`, `update` and\n"
    "`destroy` use --owner-pid, then INPUTSPLIT_PAD_OWNER_PID, then their parent process.\n"
    "`feed` defaults to its own process. Point --owner-pid (or the environment variable) at\n"
    "a process that stays alive when separate commands should share one pad.\n"
    "\n"
    "Examples:\n"
    "  inputsplit-pad create --slot 0 --owner-pid 1234 --name \"Bot pad\"\n"
    "  inputsplit-pad update --slot 0 --owner-pid 1234 --buttons 0x1000 --left-trigger 200\n"
    "  printf '{\"buttons\":4096}\\n{\"thumbLX\":20000,\"thumbLY\":-12000}\\n' |\n"
    "    inputsplit-pad feed --slot 0 --create --rumble\n";

CommandLine ParseCommandLine(int argc, wchar_t** argv) {
  CommandLine result;
  for (int i = 1; i < argc; ++i) {
    const std::string arg = ToUtf8(argv[i]);
    if (arg == "--help" || arg == "-h" || arg == "/?") {
      result.flags.push_back("help");
      continue;
    }
    if (arg.rfind("--", 0) == 0) {
      const size_t eq = arg.find('=');
      const std::string name = arg.substr(2, eq == std::string::npos ? std::string::npos : eq - 2);
      if (name == "follow" || name == "create" || name == "rumble") {
        result.flags.push_back(name);
        continue;
      }
      std::string value;
      if (eq != std::string::npos) {
        value = arg.substr(eq + 1);
      } else if (i + 1 < argc) {
        value = ToUtf8(argv[++i]);
      } else {
        Fail("invalidArgs", "--" + name + " needs a value.");
      }
      result.options.emplace_back(name, value);
      continue;
    }
    if (result.command.empty()) {
      result.command = arg;
    } else {
      Fail("invalidArgs", "Unexpected argument: " + arg);
    }
  }
  return result;
}

// Adds touchpad fields from --touch-* / --touch2-* options onto params["touchpad"].
void AddTouchpadOptions(const CommandLine& args, Json& params) {
  Json touchpad = Json::object();
  if (args.Value("touch-click")) touchpad["click"] = args.Bool("touch-click", false);
  if (args.Value("touch-width")) {
    touchpad["width"] = static_cast<int>(args.Integer("touch-width", 1, 4096));
  }
  if (args.Value("touch-height")) {
    touchpad["height"] = static_cast<int>(args.Integer("touch-height", 1, 4096));
  }
  struct ContactOptions {
    const char* prefix;
    bool second;
  };
  const ContactOptions contacts[] = {{"touch", false}, {"touch2", true}};
  bool sentContacts = false;
  Json list = Json::array();
  for (const auto& contact : contacts) {
    const std::string prefix = contact.prefix;
    const std::string xName = prefix + "-x";
    const std::string yName = prefix + "-y";
    const std::string activeName = prefix + "-active";
    const std::string idName = prefix + "-id";
    const bool hasX = args.Value(xName).has_value();
    const bool hasY = args.Value(yName).has_value();
    const bool hasActive = args.Value(activeName).has_value();
    const bool hasId = args.Value(idName).has_value();
    if (hasX || hasY || hasActive || hasId) sentContacts = true;
    Json entry = Json::object();
    entry["id"] = hasId ? static_cast<int>(args.Integer(idName, 0, 127))
                        : (contact.second ? 1 : 0);
    entry["active"] = hasActive ? args.Bool(activeName, false) : (hasX || hasY);
    entry["x"] = hasX ? static_cast<int>(args.Integer(xName, 0, 4095)) : 0;
    entry["y"] = hasY ? static_cast<int>(args.Integer(yName, 0, 4095)) : 0;
    list.push_back(entry);
  }
  if (sentContacts) touchpad["contacts"] = list;
  if (!touchpad.empty()) params["touchpad"] = touchpad;
}

Json PadStateParams(const Json& state, int slot, uint32_t ownerPid) {
  static const char* kFields[] = {"connected",  "buttons",   "leftTrigger", "rightTrigger",
                                  "thumbLX",    "thumbLY",   "thumbRX",     "thumbRY",
                                  "touchpad"};
  Json params = Json::object();
  params["slot"] = slot;
  params["ownerPid"] = ownerPid;
  bool any = false;
  for (const char* field : kFields) {
    if (state.contains(field)) {
      params[field] = state[field];
      any = true;
    }
  }
  if (!any) {
    Fail("invalidArgs", "A pad state line needs at least one of: buttons, leftTrigger, "
                        "rightTrigger, thumbLX, thumbLY, thumbRX, thumbRY, touchpad, "
                        "connected.");
  }
  return params;
}

int RunList() {
  PipeClient client;
  const Json pads = client.Request("listVirtualPads", Json::object());
  const Json controllers = client.Request("listControllers", Json::object());
  WriteJsonLine(stdout, Json{{"controllers", controllers.value("controllers", Json::array())},
                             {"virtualPads", pads.value("virtualPads", Json::array())}});
  return 0;
}

int RunCreate(const CommandLine& args) {
  const uint32_t ownerPid = ResolveOwner(args.OwnerPid(), false);
  Json params = Json::object();
  if (const auto slot = args.Value("slot")) {
    params["slot"] = static_cast<int>(args.Integer("slot", 0, 3));
  }
  if (const auto name = args.Value("name")) params["name"] = *name;
  if (args.Value("vendor-id")) {
    params["vendorId"] = static_cast<int>(args.Integer("vendor-id", 0, 0xFFFF));
  }
  if (args.Value("product-id")) {
    params["productId"] = static_cast<int>(args.Integer("product-id", 0, 0xFFFF));
  }
  if (args.Value("connected")) params["connected"] = args.Bool("connected", true);
  AddTouchpadOptions(args, params);
  params["ownerPid"] = ownerPid;
  PipeClient client;
  WriteJsonLine(stdout, client.Request("createVirtualPad", params));
  return 0;
}

int RunUpdate(const CommandLine& args) {
  const int slot = static_cast<int>(args.Integer("slot", 0, 3));
  const uint32_t ownerPid = ResolveOwner(args.OwnerPid(), false);
  Json params = Json::object();
  params["slot"] = slot;
  params["ownerPid"] = ownerPid;
  const struct {
    const char* option;
    const char* field;
    long long minValue;
    long long maxValue;
  } kNumbers[] = {
      {"buttons", "buttons", 0, 0xFFFF},
      {"left-trigger", "leftTrigger", 0, 255},
      {"right-trigger", "rightTrigger", 0, 255},
      {"lx", "thumbLX", -32768, 32767},
      {"ly", "thumbLY", -32768, 32767},
      {"rx", "thumbRX", -32768, 32767},
      {"ry", "thumbRY", -32768, 32767},
  };
  for (const auto& field : kNumbers) {
    if (args.Value(field.option)) {
      params[field.field] =
          static_cast<int>(args.Integer(field.option, field.minValue, field.maxValue));
    }
  }
  if (args.Value("connected")) params["connected"] = args.Bool("connected", true);
  AddTouchpadOptions(args, params);
  PipeClient client;
  WriteJsonLine(stdout, client.Request("updateVirtualPad", params));
  return 0;
}

int RunDestroy(const CommandLine& args) {
  const int slot = static_cast<int>(args.Integer("slot", 0, 3));
  const uint32_t ownerPid = ResolveOwner(args.OwnerPid(), false);
  PipeClient client;
  WriteJsonLine(stdout, client.Request(
                            "destroyVirtualPad",
                            Json{{"slot", slot}, {"ownerPid", ownerPid}}));
  return 0;
}

int RunRumble(const CommandLine& args) {
  const int slot = static_cast<int>(args.Integer("slot", 0, 3));
  const bool follow = args.HasFlag("follow");
  const auto interval = std::chrono::milliseconds(
      args.Integer("interval-ms", 10, 60000, static_cast<long long>(50)));
  PipeClient client;
  auto findPad = [&]() -> Json {
    const Json result = client.Request("listVirtualPads", Json::object());
    const Json pads = result.value("virtualPads", Json::array());
    for (const Json& pad : pads) {
      if (pad.value("slot", -1) == slot) return pad;
    }
    Fail("virtualPadNotFound", "No virtual pad in XInput slot " + std::to_string(slot) + ".");
  };
  auto report = [&](const Json& pad) {
    const Json rumble = pad.value("rumble", Json::object());
    WriteJsonLine(stdout, Json{{"slot", slot},
                               {"left", rumble.value("left", 0)},
                               {"right", rumble.value("right", 0)},
                               {"sequence", rumble.value("sequence", 0)}});
  };
  Json pad = findPad();
  report(pad);
  if (!follow) return 0;
  uint32_t lastSequence = pad.value("rumble", Json::object()).value("sequence", 0u);
  for (;;) {
    std::this_thread::sleep_for(interval);
    pad = findPad();
    const uint32_t sequence = pad.value("rumble", Json::object()).value("sequence", 0u);
    if (sequence != lastSequence) {
      lastSequence = sequence;
      report(pad);
    }
  }
}

int RunFeed(const CommandLine& args) {
  const int slot = static_cast<int>(args.Integer("slot", 0, 3));
  const uint32_t ownerPid = ResolveOwner(args.OwnerPid(), true);
  const bool watchRumble = args.HasFlag("rumble");
  const auto interval = std::chrono::milliseconds(
      args.Integer("interval-ms", 10, 60000, static_cast<long long>(50)));

  PipeClient client;
  if (args.HasFlag("create")) {
    Json create = Json::object();
    create["slot"] = slot;
    create["ownerPid"] = ownerPid;
    if (const auto name = args.Value("name")) create["name"] = *name;
    client.Request("createVirtualPad", create);
  }

  struct ReaderState {
    std::mutex mutex;
    std::condition_variable wake;
    std::deque<std::string> lines;
    bool inputClosed = false;
  };
  auto state = std::make_shared<ReaderState>();
  std::thread([state] {
    std::string line;
    while (std::getline(std::cin, line)) {
      {
        std::lock_guard<std::mutex> lock(state->mutex);
        state->lines.push_back(std::move(line));
      }
      state->wake.notify_one();
    }
    {
      std::lock_guard<std::mutex> lock(state->mutex);
      state->inputClosed = true;
    }
    state->wake.notify_one();
  }).detach();

  WriteJsonLine(stdout, Json{{"event", "ready"}, {"slot", slot}, {"ownerPid", ownerPid}});
  uint32_t lastRumbleSequence = 0;
  bool haveRumble = false;
  auto nextRumblePoll = std::chrono::steady_clock::now();
  auto pollRumble = [&]() {
    if (!watchRumble) return;
    const Json result = client.Request("listVirtualPads", Json::object());
    for (const Json& pad : result.value("virtualPads", Json::array())) {
      if (pad.value("slot", -1) != slot) continue;
      const Json rumble = pad.value("rumble", Json::object());
      const uint32_t sequence = rumble.value("sequence", 0u);
      if (!haveRumble || sequence != lastRumbleSequence) {
        haveRumble = true;
        lastRumbleSequence = sequence;
        WriteJsonLine(stdout, Json{{"event", "rumble"},
                                   {"slot", slot},
                                   {"left", rumble.value("left", 0)},
                                   {"right", rumble.value("right", 0)},
                                   {"sequence", sequence}});
      }
      return;
    }
    Fail("virtualPadNotFound", "The virtual pad disappeared from XInput slot " +
                                   std::to_string(slot) + ".");
  };

  for (;;) {
    std::string line;
    bool haveLine = false;
    bool closed = false;
    {
      std::unique_lock<std::mutex> lock(state->mutex);
      state->wake.wait_for(lock, std::chrono::milliseconds(5),
                           [&] { return !state->lines.empty() || state->inputClosed; });
      if (!state->lines.empty()) {
        line = std::move(state->lines.front());
        state->lines.pop_front();
        haveLine = true;
      }
      closed = state->inputClosed;
    }
    if (haveLine) {
      while (!line.empty() && (line.back() == '\r' || line.back() == ' ' || line.back() == '\t')) {
        line.pop_back();
      }
      if (!line.empty()) {
        const Json padState = Json::parse(line, nullptr, false);
        if (padState.is_discarded() || !padState.is_object()) {
          Fail("invalidArgs", "Each feed line must be a JSON object of pad state fields.");
        }
        const Json result =
            client.Request("updateVirtualPad", PadStateParams(padState, slot, ownerPid));
        if (watchRumble) {
          const Json rumble = result.value("rumble", Json::object());
          const uint32_t sequence = rumble.value("sequence", 0u);
          if (!haveRumble || sequence != lastRumbleSequence) {
            haveRumble = true;
            lastRumbleSequence = sequence;
            WriteJsonLine(stdout, Json{{"event", "rumble"},
                                       {"slot", slot},
                                       {"left", rumble.value("left", 0)},
                                       {"right", rumble.value("right", 0)},
                                       {"sequence", sequence}});
          }
        }
      }
      continue;
    }
    if (closed) break;
    const auto now = std::chrono::steady_clock::now();
    if (now >= nextRumblePoll) {
      nextRumblePoll = now + interval;
      pollRumble();
    }
  }
  return 0;
}

}  // namespace

int wmain(int argc, wchar_t** argv) {
  _setmode(_fileno(stdin), _O_BINARY);
  _setmode(_fileno(stdout), _O_BINARY);
  _setmode(_fileno(stderr), _O_BINARY);
  try {
    const CommandLine args = ParseCommandLine(argc, argv);
    if (args.HasFlag("help") || args.command.empty()) {
      std::fputs(kUsage, args.HasFlag("help") ? stdout : stderr);
      return args.HasFlag("help") ? 0 : 2;
    }
    if (args.command == "list") return RunList();
    if (args.command == "create") return RunCreate(args);
    if (args.command == "update") return RunUpdate(args);
    if (args.command == "destroy") return RunDestroy(args);
    if (args.command == "rumble") return RunRumble(args);
    if (args.command == "feed") return RunFeed(args);
    Fail("invalidArgs", "Unknown command: " + args.command + " (try --help)");
  } catch (const CliError& error) {
    WriteJsonLine(stderr, Json{{"error", {{"code", error.code}, {"message", error.message}}}});
    return 1;
  } catch (const Json::exception& error) {
    WriteJsonLine(stderr, Json{{"error", {{"code", "invalidArgs"}, {"message", error.what()}}}});
    return 1;
  } catch (const std::exception& error) {
    WriteJsonLine(stderr, Json{{"error", {{"code", "error"}, {"message", error.what()}}}});
    return 1;
  }
  return 2;
}
