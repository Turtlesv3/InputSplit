// focus_spoof.cpp — make "am I the focused window?" checks inside the game say yes.
//
// Engines often ask Windows directly instead of tracking WM_ACTIVATE*, e.g. "is the
// foreground window one of mine?". While isolation is active we answer with the game
// window whenever the real answer would point outside the game. Calls that would move
// the shared focus to the game (SetForegroundWindow, SetActiveWindow, SetFocus) become
// no-ops for the same reason.
//
// Origin: NoFocusLoss (GetForegroundWindow detour) and ProtoInput FocusHook.cpp
// (GetForegroundWindow / GetActiveWindow / GetFocus / WindowFromPoint / GetCapture /
// GetGUIThreadInfo / Set* detours). See THIRD_PARTY_NOTICES.md.
// Difference: we keep the real answer when it already points to one of the game's own
// windows, so in-game dialogs keep working.
#include "modules.h"

#include "hook_state.h"
#include "minhook_util.h"

namespace inputsplit::hook {
namespace {

using GetWindowFn = HWND(WINAPI*)();
using WindowFromPointFn = HWND(WINAPI*)(POINT);
using GetGUIThreadInfoFn = BOOL(WINAPI*)(DWORD, GUITHREADINFO*);
using SetForegroundWindowFn = BOOL(WINAPI*)(HWND);
using SetActiveWindowFn = HWND(WINAPI*)(HWND);
using SetFocusFn = HWND(WINAPI*)(HWND);

GetWindowFn g_realGetForegroundWindow = nullptr;
GetWindowFn g_realGetActiveWindow = nullptr;
GetWindowFn g_realGetFocus = nullptr;
GetWindowFn g_realGetCapture = nullptr;
WindowFromPointFn g_realWindowFromPoint = nullptr;
GetGUIThreadInfoFn g_realGetGUIThreadInfo = nullptr;
SetForegroundWindowFn g_realSetForegroundWindow = nullptr;
SetActiveWindowFn g_realSetActiveWindow = nullptr;
SetFocusFn g_realSetFocus = nullptr;

HWND SpoofIfForeign(HWND real) {
  if (!IsActive(proto::kFeatureFocusSpoof)) return real;
  if (IsOwnWindow(real)) return real;
  HWND game = GameWindow();
  return game != nullptr ? game : real;
}

HWND WINAPI DetourGetForegroundWindow() {
  return SpoofIfForeign(g_realGetForegroundWindow());
}

// GetActiveWindow/GetFocus are per-thread and return NULL when the thread's window is not
// active, which is exactly the case we need to hide.
HWND WINAPI DetourGetActiveWindow() {
  return SpoofIfForeign(g_realGetActiveWindow());
}

HWND WINAPI DetourGetFocus() {
  return SpoofIfForeign(g_realGetFocus());
}

HWND WINAPI DetourGetCapture() {
  return SpoofIfForeign(g_realGetCapture());
}

HWND WINAPI DetourWindowFromPoint(POINT point) {
  return SpoofIfForeign(g_realWindowFromPoint(point));
}

BOOL WINAPI DetourGetGUIThreadInfo(DWORD threadId, GUITHREADINFO* info) {
  BOOL result = g_realGetGUIThreadInfo(threadId, info);
  if (result && info != nullptr && IsActive(proto::kFeatureFocusSpoof)) {
    info->hwndActive = SpoofIfForeign(info->hwndActive);
    info->hwndFocus = SpoofIfForeign(info->hwndFocus);
    info->hwndCapture = SpoofIfForeign(info->hwndCapture);
  }
  return result;
}

BOOL WINAPI DetourSetForegroundWindow(HWND hwnd) {
  if (IsActive(proto::kFeatureFocusSpoof)) return TRUE;  // never steal the real focus
  return g_realSetForegroundWindow(hwnd);
}

// SetActiveWindow/SetFocus return the previously active/focused window. Swallow the call
// but answer with the same (spoofed) view the matching getter would have given.
HWND WINAPI DetourSetActiveWindow(HWND hwnd) {
  if (IsActive(proto::kFeatureFocusSpoof)) return SpoofIfForeign(g_realGetActiveWindow());
  return g_realSetActiveWindow(hwnd);
}

HWND WINAPI DetourSetFocus(HWND hwnd) {
  if (IsActive(proto::kFeatureFocusSpoof)) return SpoofIfForeign(g_realGetFocus());
  return g_realSetFocus(hwnd);
}

}  // namespace

bool RealGetGUIThreadInfo(DWORD threadId, GUITHREADINFO* info) {
  if (g_realGetGUIThreadInfo != nullptr) return g_realGetGUIThreadInfo(threadId, info) != FALSE;
  return GetGUIThreadInfo(threadId, info) != FALSE;
}

bool InstallFocusSpoofHooks() {
  static bool installed = false;
  if (installed) return true;
  bool ok = CreateApiHook(L"user32.dll", "GetForegroundWindow", &DetourGetForegroundWindow,
                          &g_realGetForegroundWindow);
  ok = CreateApiHook(L"user32.dll", "GetActiveWindow", &DetourGetActiveWindow,
                     &g_realGetActiveWindow) && ok;
  ok = CreateApiHook(L"user32.dll", "GetFocus", &DetourGetFocus, &g_realGetFocus) && ok;
  ok = CreateApiHook(L"user32.dll", "GetCapture", &DetourGetCapture, &g_realGetCapture) && ok;
  ok = CreateApiHook(L"user32.dll", "WindowFromPoint", &DetourWindowFromPoint,
                     &g_realWindowFromPoint) && ok;
  ok = CreateApiHook(L"user32.dll", "GetGUIThreadInfo", &DetourGetGUIThreadInfo,
                     &g_realGetGUIThreadInfo) && ok;
  ok = CreateApiHook(L"user32.dll", "SetForegroundWindow", &DetourSetForegroundWindow,
                     &g_realSetForegroundWindow) && ok;
  ok = CreateApiHook(L"user32.dll", "SetActiveWindow", &DetourSetActiveWindow,
                     &g_realSetActiveWindow) && ok;
  ok = CreateApiHook(L"user32.dll", "SetFocus", &DetourSetFocus, &g_realSetFocus) && ok;
  const bool applied = ApplyQueuedHooks();
  installed = ok && applied;
  return installed;
}

}  // namespace inputsplit::hook

// Diagnostic export for InputSplitProbe: the real foreground state even while the focus
// spoof hooks are active. Not used by the helper.
extern "C" BOOL WINAPI InputSplitRealGetGUIThreadInfo(DWORD threadId, GUITHREADINFO* info) {
  return inputsplit::hook::RealGetGUIThreadInfo(threadId, info) ? TRUE : FALSE;
}
