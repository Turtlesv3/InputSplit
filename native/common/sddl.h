// Security descriptor shared by every named pipe the helper creates.
#pragma once

#include <string>

namespace inputsplit {

// "D:P(A;;GA;;;SY)(A;;GA;;;<user SID>)" - only SYSTEM and the current user get access.
inline std::wstring UserOnlySddl(const std::wstring& userSid) {
  return L"D:P(A;;GA;;;SY)(A;;GA;;;" + userSid + L")";
}

}  // namespace inputsplit
