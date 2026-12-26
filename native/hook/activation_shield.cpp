// activation_shield.cpp — the game's windows never hear "you lost focus".
//
// When another window becomes active, Windows *sends* (not posts) WM_ACTIVATE,
// WM_ACTIVATEAPP, WM_NCACTIVATE and WM_KILLFOCUS directly to the game's window procedure.
// Most games pause, mute or stop reading input in response. We insert our own window
// procedure in front of the game's ("subclassing") and do not forward those messages.
//
// The same procedure handles other *sent* messages that a GetMessage hook cannot see:
// WM_MOUSEACTIVATE (a click on the TV must not activate the game) and keyboard messages
// delivered by SendMessage. It also presents background WM_INPUT from controllers as normal
// input and runs Raw Input re-registration on the game's thread (rawinput_bridge.cpp).
//
// Click isolation: while the mouse is blocked, the game's top-level windows also get
// WS_EX_NOACTIVATE (and lose it again when isolation stops). Refusing WM_MOUSEACTIVATE is
// not enough on its own: Windows deactivates the current foreground window *before* it
// sends WM_MOUSEACTIVATE to the clicked window, so a refusal leaves the desktop with no
// foreground window at all (the game then stalls until another window is clicked). With
// WS_EX_NOACTIVATE the shell never picks the game as a click-activation target, the other
// app stays in front, and the game never notices the click.
//
// Origin: NoFocusLoss NewWndProc (list of swallowed messages). Improvements: all top-level
// windows of the process, hidden windows and message-only windows are covered (NoFocusLoss
// handled only the largest one), windows created later are picked up by a periodic
// re-scan, ANSI/Unicode windows are handled separately, and the original procedure is
// restored when isolation stops.
#include "modules.h"

#include "hook_state.h"
#include "log.h"

namespace inputsplit::hook {
namespace {

// Hidden and message-only windows share this table, so leave room for frameworks (CEF,
// Electron, .NET) that create dozens of helper windows next to the visible game window.
constexpr int kMaxWindows = 128;

struct Entry {
  HWND hwnd = nullptr;
  WNDPROC original = nullptr;
  bool unicode = true;
  bool inChain = false;   // our procedure is still part of the window's subclass chain
  bool topLevel = false;  // enumerated by EnumWindows (message-only windows cannot be clicked)
  bool noActivate = false;  // we added WS_EX_NOACTIVATE and have to remove it again
};

SRWLOCK g_lock = SRWLOCK_INIT;
Entry g_entries[kMaxWindows];

// Both helpers require g_lock to be held (shared or exclusive).
Entry* FindLocked(HWND hwnd) {
  for (Entry& entry : g_entries) {
    if (entry.hwnd == hwnd) return &entry;
  }
  return nullptr;
}

bool Lookup(HWND hwnd, Entry& out) {
  AcquireSRWLockShared(&g_lock);
  const Entry* found = FindLocked(hwnd);
  if (found != nullptr) out = *found;
  ReleaseSRWLockShared(&g_lock);
  return found != nullptr;
}

void Forget(HWND hwnd) {
  AcquireSRWLockExclusive(&g_lock);
  for (Entry& entry : g_entries) {
    if (entry.hwnd == hwnd) entry = Entry{};
  }
  ReleaseSRWLockExclusive(&g_lock);
}

// Adds or removes WS_EX_NOACTIVATE on `hwnd`. Returns true if the style changed.
//
// SetWindowLongPtr(GWL_EXSTYLE) may send WM_STYLECHANGING / WM_STYLECHANGED to the window
// procedure, and ShieldProc takes g_lock, so g_lock must NOT be held across the call. The
// only caller is the pipe worker thread (SyncShield), never the window thread itself.
bool SetNoActivate(HWND hwnd, bool wanted) {
  bool isTopLevel = false;
  bool applied = false;
  AcquireSRWLockShared(&g_lock);
  Entry* entry = FindLocked(hwnd);
  if (entry != nullptr) {
    isTopLevel = entry->topLevel;
    applied = entry->noActivate;
  }
  ReleaseSRWLockShared(&g_lock);
  if (!isTopLevel || applied == wanted || !IsWindow(hwnd)) return false;

  LONG_PTR style = GetWindowLongPtrW(hwnd, GWL_EXSTYLE);
  if (wanted) {
    if ((style & WS_EX_NOACTIVATE) != 0) return false;  // the game refuses activation itself
    SetLastError(0);
    LONG_PTR previous = SetWindowLongPtrW(hwnd, GWL_EXSTYLE, style | WS_EX_NOACTIVATE);
    if (previous == 0 && GetLastError() != 0) {
      Log(LogLevel::Warn, "Could not make a game window non-activating (error %lu)", GetLastError());
      return false;
    }
  } else if ((style & WS_EX_NOACTIVATE) != 0) {
    // Clear only the bit we added; keep any other style change the game made in the meantime.
    SetLastError(0);
    LONG_PTR previous = SetWindowLongPtrW(hwnd, GWL_EXSTYLE,
                                          style & ~static_cast<LONG_PTR>(WS_EX_NOACTIVATE));
    if (previous == 0 && GetLastError() != 0) {
      // Leave noActivate set: the next sync sees the bit is still there and tries again.
      Log(LogLevel::Warn, "Could not restore click activation on a game window (error %lu)",
          GetLastError());
      return false;
    }
  }

  AcquireSRWLockExclusive(&g_lock);
  entry = FindLocked(hwnd);
  if (entry != nullptr) entry->noActivate = wanted;
  ReleaseSRWLockExclusive(&g_lock);
  return true;
}

LRESULT CALLBACK ShieldProc(HWND hwnd, UINT msg, WPARAM wParam, LPARAM lParam) {
  Entry entry;
  if (!Lookup(hwnd, entry) || entry.original == nullptr) {
    return DefWindowProcW(hwnd, msg, wParam, lParam);  // should never happen
  }
  auto callOriginal = [&]() -> LRESULT {
    return entry.unicode ? CallWindowProcW(entry.original, hwnd, msg, wParam, lParam)
                         : CallWindowProcA(entry.original, hwnd, msg, wParam, lParam);
  };
  auto callDefault = [&]() -> LRESULT {
    return entry.unicode ? DefWindowProcW(hwnd, msg, wParam, lParam)
                         : DefWindowProcA(hwnd, msg, wParam, lParam);
  };

  if (msg == WM_NCDESTROY) {
    LRESULT result = callOriginal();
    Forget(hwnd);
    return result;
  }

  // Keys from the controller (key_emulation.cpp): delivered without the marker bit.
  if (IsKeyboardMessage(msg) && (lParam & proto::kSyntheticKeyBit)) {
    lParam &= ~static_cast<LPARAM>(proto::kSyntheticKeyBit);
    return callOriginal();
  }

  LRESULT syncResult = 0;
  if (HandleRawInputSyncMessage(msg, syncResult)) return syncResult;

  // Raw input that Windows delivers only because of RIDEV_INPUTSINK (rawinput_bridge.cpp) is
  // marked "background"; some engines drop it, so present it as normal input.
  if (msg == WM_INPUT && GET_RAWINPUT_CODE_WPARAM(wParam) == RIM_INPUTSINK &&
      IsActive(proto::kFeatureXInputBackground)) {
    wParam = (wParam & ~static_cast<WPARAM>(0xFF)) | RIM_INPUT;
  }

  if (IsActive(proto::kFeatureActivationShield)) {
    switch (msg) {
      case WM_ACTIVATE:
        if (LOWORD(wParam) == WA_INACTIVE) {
          Count(g_counters.swallowedFocusEvents);
          return 0;
        }
        break;
      case WM_ACTIVATEAPP:
        if (wParam == FALSE) {
          Count(g_counters.swallowedFocusEvents);
          return 0;
        }
        break;
      case WM_NCACTIVATE:
        if (wParam == FALSE) {
          // Let Windows update the title bar normally, but keep the game unaware.
          Count(g_counters.swallowedFocusEvents);
          return callDefault();
        }
        break;
      case WM_KILLFOCUS:
        Count(g_counters.swallowedFocusEvents);
        return 0;
      case WM_IME_SETCONTEXT:
        if (wParam == FALSE) return 0;
        break;
      default:
        break;
    }
  }

  if (IsActive(proto::kFeatureBlockMouse)) {
    if (msg == WM_MOUSEACTIVATE) {
      Count(g_counters.blockedMouse);
      // Return MA_NOACTIVATE, not MA_NOACTIVATEANDEAT: GetMessage sends WM_MOUSEACTIVATE
      // before delivering a queued mouse message, and eating it there makes GetMessage
      // keep blocking. The game's UI thread pumps messages while holding its state lock,
      // so a held, stationary mouse button would freeze the whole game. The click is
      // still hidden: queued mouse messages become WM_NULL in input_block.cpp and sent
      // mouse messages are swallowed below.
      return MA_NOACTIVATE;
    }
    if (msg == WM_SETCURSOR) return callDefault();  // the game must not hide the shared cursor
    if (IsMouseMessage(msg)) {
      Count(g_counters.blockedMouse);
      return (msg >= WM_NCMOUSEMOVE && msg <= WM_NCXBUTTONDBLCLK) ? callDefault() : 0;
    }
  }

  if (IsActive(proto::kFeatureBlockKeyboard) && IsKeyboardMessage(msg)) {
    Count(g_counters.blockedKeyboard);
    return 0;  // not even DefWindowProc: Alt+F4 typed elsewhere must never close the game
  }

  return callOriginal();
}

void Subclass(HWND hwnd, bool topLevel) {
  bool unicode = IsWindowUnicode(hwnd) != FALSE;
  auto current = reinterpret_cast<WNDPROC>(unicode ? GetWindowLongPtrW(hwnd, GWLP_WNDPROC)
                                                   : GetWindowLongPtrA(hwnd, GWLP_WNDPROC));
  if (current == ShieldProc || current == nullptr) return;

  // Register first, so messages arriving right after SetWindowLongPtr find the entry.
  AcquireSRWLockExclusive(&g_lock);
  Entry* slot = nullptr;
  for (Entry& entry : g_entries) {
    if (entry.hwnd == hwnd) slot = &entry;
  }
  if (slot != nullptr && slot->inChain) {
    // The game subclassed the window on top of us: messages still pass through ShieldProc
    // on their way down the chain. Installing ShieldProc at the top again would overwrite
    // `original` with a procedure that calls ShieldProc, making every message recurse.
    ReleaseSRWLockExclusive(&g_lock);
    return;
  }
  if (slot == nullptr) {
    for (Entry& entry : g_entries) {
      if (entry.hwnd == nullptr || !IsWindow(entry.hwnd)) {
        entry = Entry{};
        slot = &entry;
        break;
      }
    }
  }
  if (slot != nullptr) {
    slot->hwnd = hwnd;
    slot->original = current;
    slot->unicode = unicode;
    slot->inChain = true;
    slot->topLevel = topLevel;
  }
  ReleaseSRWLockExclusive(&g_lock);

  if (slot == nullptr) {
    Log(LogLevel::Warn, "Too many windows to protect; skipping one");
    return;
  }

  LONG_PTR previous = unicode
      ? SetWindowLongPtrW(hwnd, GWLP_WNDPROC, reinterpret_cast<LONG_PTR>(&ShieldProc))
      : SetWindowLongPtrA(hwnd, GWLP_WNDPROC, reinterpret_cast<LONG_PTR>(&ShieldProc));
  if (previous == 0) {
    Log(LogLevel::Warn, "SetWindowLongPtr failed (error %lu)", GetLastError());
    Forget(hwnd);
  }
}

struct EnumContext {
  DWORD pid;
  HWND game;
  bool includeHidden;
  bool topLevel;
};

BOOL CALLBACK SubclassCallback(HWND hwnd, LPARAM param) {
  auto* context = reinterpret_cast<EnumContext*>(param);
  DWORD pid = 0;
  GetWindowThreadProcessId(hwnd, &pid);
  if (pid == context->pid &&
      (context->includeHidden || hwnd == context->game || IsWindowVisible(hwnd))) {
    Subclass(hwnd, context->topLevel);
  }
  return TRUE;
}

// Applies (or removes) WS_EX_NOACTIVATE on every protected top-level window. Called after
// every shield scan so windows created since the last scan are covered too.
void SyncNoActivate(bool wanted) {
  HWND targets[kMaxWindows];
  int count = 0;
  AcquireSRWLockShared(&g_lock);
  for (const Entry& entry : g_entries) {
    if (entry.hwnd != nullptr && entry.topLevel && count < kMaxWindows) {
      targets[count++] = entry.hwnd;
    }
  }
  ReleaseSRWLockShared(&g_lock);

  int changed = 0;
  for (int i = 0; i < count; ++i) {
    if (SetNoActivate(targets[i], wanted)) ++changed;
  }
  if (changed > 0) {
    if (wanted) {
      Log(LogLevel::Info, "Click isolation: %d game window(s) are now non-activating", changed);
    } else {
      Log(LogLevel::Info, "Click isolation: restored click activation on %d game window(s)",
          changed);
    }
  }
}

struct LargestContext {
  DWORD pid;
  HWND best;
  long long bestArea;
};

BOOL CALLBACK LargestCallback(HWND hwnd, LPARAM param) {
  auto* context = reinterpret_cast<LargestContext*>(param);
  DWORD pid = 0;
  GetWindowThreadProcessId(hwnd, &pid);
  if (pid != context->pid || !IsWindowVisible(hwnd) || GetWindow(hwnd, GW_OWNER) != nullptr) {
    return TRUE;
  }
  RECT rect{};
  GetWindowRect(hwnd, &rect);
  long long area = static_cast<long long>(rect.right - rect.left) * (rect.bottom - rect.top);
  if (area > context->bestArea) {
    context->bestArea = area;
    context->best = hwnd;
  }
  return TRUE;
}

}  // namespace

void SyncShield(bool wanted) {
  if (wanted) {
    EnumContext context{GetCurrentProcessId(), GameWindow(), true, true};
    // Register the main game window first so a crowded table never crowds it out.
    if (context.game != nullptr) Subclass(context.game, true);
    EnumWindows(&SubclassCallback, reinterpret_cast<LPARAM>(&context));
    // Message-only windows (children of HWND_MESSAGE) are not returned by EnumWindows;
    // walk them with FindWindowEx. The cap prevents a busy system from looping forever.
    context.topLevel = false;
    HWND child = nullptr;
    for (int i = 0; i < 4096; ++i) {
      HWND next = FindWindowExW(HWND_MESSAGE, child, nullptr, nullptr);
      if (next == nullptr || next == child) break;
      child = next;
      SubclassCallback(child, reinterpret_cast<LPARAM>(&context));
    }
  } else {
    // Restore original procedures where we are still at the top of the chain. If the game
    // subclassed the window after us, we stay in the chain as a pure pass-through.
    AcquireSRWLockExclusive(&g_lock);
    for (Entry& entry : g_entries) {
      if (entry.hwnd == nullptr || !entry.inChain) continue;
      if (!IsWindow(entry.hwnd)) {
        entry = Entry{};
        continue;
      }
      auto current = reinterpret_cast<WNDPROC>(entry.unicode
                                                   ? GetWindowLongPtrW(entry.hwnd, GWLP_WNDPROC)
                                                   : GetWindowLongPtrA(entry.hwnd, GWLP_WNDPROC));
      if (current == ShieldProc) {
        if (entry.unicode) {
          SetWindowLongPtrW(entry.hwnd, GWLP_WNDPROC, reinterpret_cast<LONG_PTR>(entry.original));
        } else {
          SetWindowLongPtrA(entry.hwnd, GWLP_WNDPROC, reinterpret_cast<LONG_PTR>(entry.original));
        }
        // Keep `original` so a message already inside ShieldProc can still forward it.
        entry.inChain = false;
      }
    }
    ReleaseSRWLockExclusive(&g_lock);
  }
  // Click isolation goes with the mouse block: a click on the game must not deactivate the
  // foreground window, and the game's windows must become click-activatable again as soon
  // as isolation stops (or the mouse block is switched off).
  SyncNoActivate(wanted && IsActive(proto::kFeatureBlockMouse));
}

uint32_t ShieldWindowCount() {
  uint32_t count = 0;
  AcquireSRWLockShared(&g_lock);
  for (const Entry& entry : g_entries) {
    if (entry.hwnd != nullptr && entry.inChain) ++count;
  }
  ReleaseSRWLockShared(&g_lock);
  return count;
}

bool ShieldCovers(HWND hwnd) {
  Entry entry;
  return hwnd != nullptr && Lookup(hwnd, entry) && entry.inChain;
}

void WakeGame(HWND game) {
  // When the user presses "Start" in InputSplit, the game has *already* been told that it
  // lost focus and is probably paused. The shield only hides future deactivations, so the
  // game is told once that it is active again. This is a single set of posted messages,
  // not a loop (ProtoInput's FocusMessageLoop re-sends them every 5 ms).
  if (game == nullptr) return;
  // GetForegroundWindow and GetGUIThreadInfo are spoofed inside this process; ask the real
  // GetGUIThreadInfo so a game that is genuinely in front is not woken a second time.
  GUITHREADINFO info{};
  info.cbSize = sizeof(info);
  if (RealGetGUIThreadInfo(0, &info) && IsOwnWindow(info.hwndActive)) return;  // already in front
  PostMessageW(game, WM_ACTIVATEAPP, TRUE, 0);
  PostMessageW(game, WM_ACTIVATE, WA_ACTIVE, 0);
  PostMessageW(game, WM_SETFOCUS, 0, 0);
  Log(LogLevel::Info, "Told the game it is active again");
}

HWND FindMainWindow() {
  LargestContext context{GetCurrentProcessId(), nullptr, 0};
  EnumWindows(&LargestCallback, reinterpret_cast<LPARAM>(&context));
  return context.best;
}

}  // namespace inputsplit::hook
