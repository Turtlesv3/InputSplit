#include "safety.h"

#include "product_config.h"

#include <tlhelp32.h>

#include "injector.h"
#include "util.h"

namespace inputsplit::helper {
namespace {

struct Signature {
  const wchar_t* pattern;  // lower-case
  const char* product;
};

// Modules loaded into a protected game. Matched as a prefix of the module file name.
const Signature kModuleSignatures[] = {
    {L"easyanticheat", "Easy Anti-Cheat"},
    {L"beclient", "BattlEye"},
    {L"battleye", "BattlEye"},
    {L"bedaisy", "BattlEye"},
    {L"xigncode", "XIGNCODE3"},
    {L"x3.xem", "XIGNCODE3"},
    {L"npggnt", "nProtect GameGuard"},
    {L"gameguard", "nProtect GameGuard"},
    {L"equ8", "EQU8"},
    {L"faceit", "FACEIT"},
    {L"mhyprot", "mhyprot"},
    {L"tersafe", "Tencent Anti-Cheat"},
    {L"ace-base", "Tencent ACE"},
    {L"ace-guard", "Tencent ACE"},
    {L"anticheatexpert", "Tencent ACE"},
    {L"pnkbstr", "PunkBuster"},
    {L"vgc", "Riot Vanguard"},
    {L"vgk", "Riot Vanguard"},
    {L"vanguard", "Riot Vanguard"},
};

// Files or folders shipped next to a protected game. Exact (case-insensitive) names.
const Signature kFolderSignatures[] = {
    {L"easyanticheat", "Easy Anti-Cheat"},
    {L"easyanticheat_eos", "Easy Anti-Cheat"},
    {L"start_protected_game.exe", "Easy Anti-Cheat"},
    {L"easyanticheat_setup.exe", "Easy Anti-Cheat"},
    {L"easyanticheat_eos_setup.exe", "Easy Anti-Cheat"},
    {L"battleye", "BattlEye"},
    {L"beservice.exe", "BattlEye"},
    {L"beservice_x64.exe", "BattlEye"},
    {L"gameguard", "nProtect GameGuard"},
    {L"xigncode", "XIGNCODE3"},
    {L"anticheatexpert", "Tencent ACE"},
    {L"ace-base", "Tencent ACE"},
    {L"ace-base.dll", "Tencent ACE"},
    {L"ace-guard", "Tencent ACE"},
    {L"ace-guard client.exe", "Tencent ACE"},
    {L"mhyprot2.sys", "mhyprot"},
    {L"mhyprot3.sys", "mhyprot"},
    {L"equ8", "EQU8"},
    {L"pnkbstra.exe", "PunkBuster"},
    {L"pbsvc.exe", "PunkBuster"},
    {L"vanguard", "Riot Vanguard"},
    {L"riot vanguard", "Riot Vanguard"},
    {L"vgc.exe", "Riot Vanguard"},
    {L"vgk.sys", "Riot Vanguard"},
    {L"faceit", "FACEIT"},
    {L"faceitclient", "FACEIT"},
    {L"faceitanticheat", "FACEIT"},
    {L"faceitclient.exe", "FACEIT"},
    {L"faceitanticheat.exe", "FACEIT"},
};

// Running kernel drivers / services installed by anti-cheat software. Matched as a prefix
// of the lower-case service name.
const Signature kServiceSignatures[] = {
    {L"vgk", "Riot Vanguard"},
    {L"vgc", "Riot Vanguard"},
    {L"easyanticheat", "Easy Anti-Cheat"},
    {L"bedaisy", "BattlEye"},
    {L"beservice", "BattlEye"},
    {L"battleye", "BattlEye"},
    {L"mhyprot", "mhyprot"},
    {L"xigncode", "XIGNCODE3"},
    {L"gameguard", "nProtect GameGuard"},
    {L"npgg", "nProtect GameGuard"},
    {L"pnkbstr", "PunkBuster"},
    {L"equ8", "EQU8"},
    {L"faceit", "FACEIT"},
    {L"ace-base", "Tencent ACE"},
    {L"ace-guard", "Tencent ACE"},
    {L"anticheatexpert", "Tencent ACE"},
};

// Folders that are shared by many games (library roots). Anti-cheat files found there do
// not belong to the selected game, so the upward search stops before them.
const wchar_t* const kLibraryRoots[] = {
    L"common", L"steamapps", L"steamlibrary", L"epic games", L"xboxgames", L"games",
    L"program files", L"program files (x86)", L"gog galaxy", L"gog games", L"ea games",
    L"origin games", L"ubisoft game launcher", L"windowsapps"};

bool IsLibraryRoot(const std::wstring& lowerName) {
  for (const wchar_t* root : kLibraryRoots) {
    if (lowerName == root) return true;
  }
  return false;
}

size_t PathDepth(const std::wstring& path) {
  size_t depth = 0;
  for (wchar_t c : path) {
    if (c == L'\\') ++depth;
  }
  return depth;
}

std::optional<std::string> ScanFolder(const std::wstring& folder) {
  WIN32_FIND_DATAW data;
  HANDLE find = FindFirstFileW((folder + L"\\*").c_str(), &data);
  if (find == INVALID_HANDLE_VALUE) return std::nullopt;
  std::optional<std::string> hit;
  do {
    std::wstring name = ToLower(data.cFileName);
    for (const Signature& signature : kFolderSignatures) {
      if (name == signature.pattern) {
        hit = signature.product;
        break;
      }
    }
  } while (!hit && FindNextFileW(find, &data));
  FindClose(find);
  return hit;
}

bool IsProcessRunning(const wchar_t* lowerExeName) {
  HANDLE snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
  if (snapshot == INVALID_HANDLE_VALUE) return false;
  PROCESSENTRY32W entry{};
  entry.dwSize = sizeof(entry);
  bool found = false;
  for (BOOL ok = Process32FirstW(snapshot, &entry); ok && !found;
       ok = Process32NextW(snapshot, &entry)) {
    found = ToLower(entry.szExeFile) == lowerExeName;
  }
  CloseHandle(snapshot);
  return found;
}

std::wstring WindowsDirectory() {
  wchar_t buffer[MAX_PATH];
  UINT length = GetWindowsDirectoryW(buffer, MAX_PATH);
  return ToLower(std::wstring(buffer, length));
}

// A running anti-cheat driver is not proof that *this* game is protected: Riot Vanguard's
// vgk service stays active on every PC with Valorant installed. Treat the service as a
// blocker only when the executable path or a loaded module ties the game to that product.
bool ServiceTiedToTarget(const std::string& product, const std::wstring& exePathLower,
                         const std::wstring& exeNameLower,
                         const std::vector<std::wstring>& modules) {
  std::wstring haystack = exePathLower + L"\\" + exeNameLower;
  for (const std::wstring& module : modules) {
    haystack += L"|";
    haystack += module;
  }
  auto has = [&](const wchar_t* hint) { return haystack.find(hint) != std::wstring::npos; };
  if (product == "Riot Vanguard") {
    return has(L"riot games") || has(L"valorant") || has(L"league of legends") ||
           has(L"riotclient") || has(L"vanguard") || has(L"vgc") || has(L"vgk");
  }
  if (product == "Easy Anti-Cheat") {
    return has(L"easyanticheat") || has(L"easy anti-cheat") || has(L"start_protected_game");
  }
  if (product == "BattlEye") {
    return has(L"battleye") || has(L"beclient") || has(L"bedaisy") || has(L"beservice");
  }
  if (product == "Tencent ACE") {
    return has(L"ace-base") || has(L"ace-guard") || has(L"anticheatexpert") || has(L"tencent");
  }
  if (product == "nProtect GameGuard") return has(L"gameguard") || has(L"npgg");
  if (product == "XIGNCODE3") return has(L"xigncode") || has(L"x3.xem");
  if (product == "mhyprot") {
    return has(L"mhyprot") || has(L"genshin") || has(L"hoyoverse") || has(L"mihoyo");
  }
  if (product == "PunkBuster") {
    return has(L"punkbuster") || has(L"pnkbstr") || has(L"pbsvc");
  }
  if (product == "EQU8") return has(L"equ8");
  if (product == "FACEIT") return has(L"faceit");
  return false;
}

}  // namespace

std::optional<std::string> FindAntiCheatInModules(const std::vector<std::wstring>& modules) {
  for (const std::wstring& module : modules) {
    for (const Signature& signature : kModuleSignatures) {
      if (module.rfind(signature.pattern, 0) == 0) return signature.product;
    }
  }
  return std::nullopt;
}

std::optional<std::string> FindAntiCheatInFolders(const std::wstring& exePath) {
  // Game executables often live a few levels below the game root, e.g.
  // <root>\Game\Binaries\Win64\Game-Win64-Shipping.exe with <root>\EasyAntiCheat.
  std::wstring folder = DirectoryOf(exePath);
  for (int level = 0; level < 4 && !folder.empty(); ++level) {
    if (PathDepth(folder) < 2) break;  // never scan a drive root or "C:\Games"
    if (IsLibraryRoot(ToLower(FileNameOf(folder)))) break;
    if (auto hit = ScanFolder(folder)) return hit;
    folder = DirectoryOf(folder);
  }
  return std::nullopt;
}

std::optional<std::string> FindAntiCheatInServices() {
  SC_HANDLE manager = OpenSCManagerW(
      nullptr, nullptr, SC_MANAGER_CONNECT | SC_MANAGER_ENUMERATE_SERVICE);
  if (manager == nullptr) return std::nullopt;  // no access: never invent a detection

  std::vector<BYTE> buffer(64 * 1024);
  DWORD resumeHandle = 0;
  std::optional<std::string> hit;
  for (;;) {
    DWORD bytesNeeded = 0;
    DWORD returned = 0;
    BOOL ok = EnumServicesStatusExW(
        manager, SC_ENUM_PROCESS_INFO, SERVICE_DRIVER, SERVICE_ACTIVE, buffer.data(),
        static_cast<DWORD>(buffer.size()), &bytesNeeded, &returned, &resumeHandle, nullptr);
    DWORD error = ok ? ERROR_SUCCESS : GetLastError();
    if (!ok && error != ERROR_MORE_DATA) break;  // SCM denied or failed: fail gracefully

    const auto* services = reinterpret_cast<const ENUM_SERVICE_STATUS_PROCESSW*>(buffer.data());
    for (DWORD i = 0; i < returned && !hit; ++i) {
      if (services[i].ServiceStatusProcess.dwCurrentState != SERVICE_RUNNING) continue;
      const wchar_t* serviceName = services[i].lpServiceName;
      std::wstring name = ToLower(serviceName != nullptr ? serviceName : L"");
      for (const Signature& signature : kServiceSignatures) {
        if (name.rfind(signature.pattern, 0) == 0) {
          hit = signature.product;
          break;
        }
      }
    }
    if (hit || ok) break;
    if (bytesNeeded <= buffer.size()) break;
    buffer.resize(bytesNeeded);
  }
  CloseServiceHandle(manager);
  return hit;
}

TargetVerdict CheckTarget(unsigned long pid, const std::wstring& hookDllPath,
                          bool allowAntiCheat) {
  TargetVerdict verdict;
  verdict.process = QueryProcess(pid, true);
  const ProcessDetails& process = verdict.process;
  auto block = [&](const char* code, const std::string& message) {
    verdict.blockers.push_back({code, message});
  };
  auto warn = [&](const char* code, const std::string& message) {
    verdict.warnings.push_back({code, message});
  };

  if (!process.exists) {
    block("processNotFound", "The process is no longer running.");
    return verdict;
  }
  const std::wstring exe = ToLower(process.exeName);
  if (pid == GetCurrentProcessId() || exe == ToLower(INPUTSPLIT_APP_EXE_NAME) ||
      exe == ToLower(INPUTSPLIT_HELPER_EXE_NAME)) {
    block("selfProcess", "InputSplit cannot isolate itself.");
    return verdict;
  }
  if (!process.accessible || !process.canInject) {
    if (process.elevated && !IsSelfElevated()) {
      block("elevated", "The game runs as administrator and InputSplit does not.");
    } else {
      block("accessDenied", "Windows denied access to the process (protected process?).");
    }
    return verdict;
  }
  if (!process.exePath.empty() && ToLower(process.exePath).rfind(WindowsDirectory() + L"\\", 0) == 0) {
    block("systemProcess", "System processes are never modified.");
    return verdict;
  }
  if (process.appContainer) {
    block("appContainer", "Sandboxed (AppContainer) apps cannot load InputSplit.");
  }
  // The 64-bit helper handles 64-bit games and 32-bit (WOW64) games; ARM64 games have no
  // matching hook DLL.
  const bool architectureSupported =
      process.architecture == SelfArchitecture() ||
      (SelfArchitecture() == Architecture::X64 && process.architecture == Architecture::X86);
  if (!architectureSupported) {
    block("unsupportedArchitecture",
          std::string("Only 64-bit and 32-bit x86 games are supported; this one is ") +
              ArchitectureName(process.architecture) + ".");
  }

  verdict.antiCheat = FindAntiCheatInModules(process.modules);
  if (!verdict.antiCheat && !process.exePath.empty()) {
    verdict.antiCheat = FindAntiCheatInFolders(process.exePath);
  }
  if (!verdict.antiCheat) {
    if (auto product = FindAntiCheatInServices()) {
      const std::wstring exePathLower = ToLower(process.exePath);
      const std::wstring exeNameLower = ToLower(process.exeName);
      if (ServiceTiedToTarget(*product, exePathLower, exeNameLower, process.modules)) {
        verdict.antiCheat = product;
      } else {
        // Always-on drivers (Vanguard) must not refuse every unrelated game on the PC.
        warn("antiCheatService",
             *product + " is running on this PC. If this game uses it, InputSplit cannot "
                         "isolate it safely.");
      }
    }
  }
  if (verdict.antiCheat && allowAntiCheat) {
    warn("antiCheat", "Protected by " + *verdict.antiCheat +
                          ". Anti-cheat protection is off: the user accepted the ban risk.");
  } else if (verdict.antiCheat) {
    block("antiCheat", "Protected by " + *verdict.antiCheat +
                           ". InputSplit never injects into anti-cheat protected games.");
  }
  const std::wstring gameHookDll = HookDllForArchitecture(hookDllPath, process.architecture);
  if (architectureSupported && !PathExists(gameHookDll)) {
    block("hookMissing", ToUtf8(FileNameOf(gameHookDll)) + " was not found next to the helper.");
  }

  if (HasModule(process, L"windows.gaming.input.dll")) {
    warn("windowsGamingInput",
         "The game uses Windows.Gaming.Input, which only delivers controller input to the "
         "focused window.");
  }
  if (HasModule(process, L"gameinput.dll")) {
    warn("gameInput", "The game uses GameInput, which by default has no background input.");
  }
  bool steamGame = HasModule(process, L"steam_api64.dll") || HasModule(process, L"steam_api.dll") ||
                   ToLower(process.exePath).find(L"\\steamapps\\") != std::wstring::npos;
  if (steamGame && IsProcessRunning(L"steam.exe")) {
    warn("steamInput",
         "Steam is running. If Steam Input is enabled for this game, Steam may map the "
         "controller to the desktop mouse when the game is not focused.");
  }
  return verdict;
}

Json VerdictToJson(const TargetVerdict& verdict) {
  auto findings = [](const std::vector<Finding>& list) {
    Json array = Json::array();
    for (const Finding& finding : list) {
      array.push_back(Json{{"code", finding.code}, {"message", finding.message}});
    }
    return array;
  };
  return Json{
      {"pid", verdict.process.pid},
      {"exePath", verdict.process.exePath.empty() ? Json(nullptr)
                                                  : Json(ToUtf8(verdict.process.exePath))},
      {"architecture", ArchitectureName(verdict.process.architecture)},
      {"blockers", findings(verdict.blockers)},
      {"warnings", findings(verdict.warnings)},
      {"antiCheat", verdict.antiCheat ? Json(*verdict.antiCheat) : Json(nullptr)},
  };
}

}  // namespace inputsplit::helper
