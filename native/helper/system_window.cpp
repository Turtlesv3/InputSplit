#include "system_window.h"

#include <windows.h>

#include <atomic>
#include <cctype>
#include <cstdlib>
#include <cstring>
#include <string>
#include <thread>

#include "displays.h"
#include "product_config.h"
#include "rpc.h"
#include "session.h"

namespace inputsplit::helper {
namespace {

constexpr int kHotkeyId = 1;
constexpr UINT kMsgSetHotkey = WM_APP + 1;  // wParam: 1 register, 0 unregister

struct HotkeySpec {
  UINT modifiers = MOD_NOREPEAT;
  UINT vk = 0;
};

std::string LowerAscii(const std::string& text) {
  std::string out = text;
  for (char& ch : out) ch = static_cast<char>(std::tolower(static_cast<unsigned char>(ch)));
  return out;
}

// Parses the product.json accelerator label ("Ctrl+Alt+Shift+Q", "Ctrl+F12", ...).
HotkeySpec ParseHotkey(const char* label) {
  HotkeySpec spec;
  std::string token;
  auto apply = [&](const std::string& part) {
    const std::string key = LowerAscii(part);
    if (key == "ctrl" || key == "control") {
      spec.modifiers |= MOD_CONTROL;
    } else if (key == "alt") {
      spec.modifiers |= MOD_ALT;
    } else if (key == "shift") {
      spec.modifiers |= MOD_SHIFT;
    } else if (key == "win") {
      spec.modifiers |= MOD_WIN;
    } else if (key.size() == 1 && std::isalpha(static_cast<unsigned char>(key[0]))) {
      spec.vk = static_cast<UINT>(std::toupper(static_cast<unsigned char>(key[0])));
    } else if (key.size() == 1 && std::isdigit(static_cast<unsigned char>(key[0]))) {
      spec.vk = static_cast<UINT>(key[0]);
    } else if (key.size() >= 2 && key[0] == 'f') {
      const int number = std::atoi(key.c_str() + 1);
      if (number >= 1 && number <= 24) spec.vk = static_cast<UINT>(VK_F1 + number - 1);
    } else if (key == "space") {
      spec.vk = VK_SPACE;
    } else if (key == "tab") {
      spec.vk = VK_TAB;
    } else if (key == "enter" || key == "return") {
      spec.vk = VK_RETURN;
    } else if (key == "esc" || key == "escape") {
      spec.vk = VK_ESCAPE;
    } else if (key == "home") {
      spec.vk = VK_HOME;
    } else if (key == "end") {
      spec.vk = VK_END;
    } else if (key == "pgup" || key == "pageup") {
      spec.vk = VK_PRIOR;
    } else if (key == "pgdn" || key == "pagedown") {
      spec.vk = VK_NEXT;
    } else if (key == "ins" || key == "insert") {
      spec.vk = VK_INSERT;
    } else if (key == "del" || key == "delete") {
      spec.vk = VK_DELETE;
    } else if (key == "left") {
      spec.vk = VK_LEFT;
    } else if (key == "right") {
      spec.vk = VK_RIGHT;
    } else if (key == "up") {
      spec.vk = VK_UP;
    } else if (key == "down") {
      spec.vk = VK_DOWN;
    }
  };
  for (const char* p = label; *p != '\0'; ++p) {
    if (*p == '+') {
      apply(token);
      token.clear();
    } else {
      token.push_back(*p);
    }
  }
  if (!token.empty()) apply(token);
  return spec;
}

HotkeySpec g_hotkey = ParseHotkey(INPUTSPLIT_DEFAULT_EMERGENCY_HOTKEY);

std::atomic<HWND> g_window{nullptr};
std::thread g_thread;
bool g_hotkeyRegistered = false;  // only touched on the window thread

LRESULT CALLBACK WindowProc(HWND hwnd, UINT msg, WPARAM wParam, LPARAM lParam) {
  switch (msg) {
    case kMsgSetHotkey:
      if (wParam != 0 && !g_hotkeyRegistered) {
        g_hotkeyRegistered = g_hotkey.vk != 0 &&
                             RegisterHotKey(hwnd, kHotkeyId, g_hotkey.modifiers, g_hotkey.vk) != FALSE;
      } else if (wParam == 0 && g_hotkeyRegistered) {
        UnregisterHotKey(hwnd, kHotkeyId);
        g_hotkeyRegistered = false;
      }
      return g_hotkeyRegistered ? 1 : 0;

    case WM_HOTKEY:
      if (wParam == kHotkeyId) {
        // Handled here, not in the UI: works even when the UI is frozen.
        std::thread([] {
          int stopped = SessionManager::Instance().StopAll("emergencyStop", 2000);
          SendEvent("emergencyStop", Json{{"stoppedSessions", stopped}});
        }).detach();
      }
      return 0;

    case WM_DISPLAYCHANGE:
      SendEvent("displaysChanged", ListDisplays());
      return 0;

    case WM_DESTROY:
      if (g_hotkeyRegistered) UnregisterHotKey(hwnd, kHotkeyId);
      g_hotkeyRegistered = false;
      PostQuitMessage(0);
      return 0;

    default:
      return DefWindowProcW(hwnd, msg, wParam, lParam);
  }
}

void Run(HANDLE ready) {
  WNDCLASSW windowClass{};
  windowClass.lpfnWndProc = WindowProc;
  windowClass.hInstance = GetModuleHandleW(nullptr);
  windowClass.lpszClassName = L"InputSplitHelperWindow";
  RegisterClassW(&windowClass);
  // A real (never shown) top-level window: message-only windows do not receive broadcasts
  // such as WM_DISPLAYCHANGE.
  HWND hwnd = CreateWindowExW(WS_EX_TOOLWINDOW, windowClass.lpszClassName,
                              INPUTSPLIT_PRODUCT_NAME L" Helper", WS_POPUP, 0, 0, 0, 0, nullptr,
                              nullptr, windowClass.hInstance, nullptr);
  g_window.store(hwnd);
  if (hwnd == nullptr) {
    LogEvent("warn", "CreateWindowEx failed with error " + std::to_string(GetLastError()));
  }
  SetEvent(ready);
  if (hwnd == nullptr) return;
  MSG msg;
  while (GetMessageW(&msg, nullptr, 0, 0) > 0) {
    TranslateMessage(&msg);
    DispatchMessageW(&msg);
  }
  g_window.store(nullptr);
}

}  // namespace

bool StartSystemWindow() {
  HANDLE ready = CreateEventW(nullptr, TRUE, FALSE, nullptr);
  g_thread = std::thread(Run, ready);
  WaitForSingleObject(ready, 5000);
  CloseHandle(ready);
  return g_window.load() != nullptr;
}

void StopSystemWindow() {
  HWND hwnd = g_window.load();
  if (hwnd != nullptr) PostMessageW(hwnd, WM_CLOSE, 0, 0);
  if (g_thread.joinable()) g_thread.join();
}

bool SetEmergencyHotkey(bool enabled) {
  HWND hwnd = g_window.load();
  if (hwnd == nullptr) return false;
  DWORD_PTR result = 0;
  SendMessageTimeoutW(hwnd, kMsgSetHotkey, enabled ? 1 : 0, 0, SMTO_ABORTIFHUNG, 2000, &result);
  return result != 0;
}

const char* EmergencyHotkeyLabel() {
  return INPUTSPLIT_DEFAULT_EMERGENCY_HOTKEY;
}

}  // namespace inputsplit::helper
