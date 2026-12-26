// virtual_pad_rules.h — pure bounds and ownership rules for virtual-pad requests.
#pragma once

#include <cstddef>
#include <cstdint>

namespace inputsplit::helper {

constexpr int64_t kTouchpadMinDimension = 1;
constexpr int64_t kTouchpadMaxDimension = 4096;
constexpr int64_t kTouchContactMaxId = 127;
constexpr int64_t kTouchContactMaxCoordinate = 4095;
constexpr size_t kTouchContactMaxCount = 2;
constexpr int64_t kMaxProcessId = 0xffffffffLL;

inline bool IsValidTouchpadDimension(int64_t value) {
  return value >= kTouchpadMinDimension && value <= kTouchpadMaxDimension;
}

inline bool IsValidTouchContactId(int64_t value) {
  return value >= 0 && value <= kTouchContactMaxId;
}

inline bool IsValidTouchContactCoordinate(int64_t value) {
  return value >= 0 && value <= kTouchContactMaxCoordinate;
}

inline bool IsValidTouchContactCount(size_t count) { return count <= kTouchContactMaxCount; }

inline bool IsValidProcessId(int64_t pid) { return pid > 0 && pid <= kMaxProcessId; }

// An explicit ownerPid only authorizes when it names the owning process exactly. Values
// outside the PID range are rejected instead of being truncated to 32 bits.
inline bool ExplicitOwnerMatches(int64_t explicitOwner, uint32_t ownerPid) {
  return IsValidProcessId(explicitOwner) &&
         static_cast<uint32_t>(explicitOwner) == ownerPid;
}

}  // namespace inputsplit::helper
