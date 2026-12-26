// control_pipe.h — local NDJSON control endpoint for external tools/agents.
//
// "\\.\pipe\InputSplit.Control" accepts the same request/response lines as stdin/stdout,
// but only exposes pad-related methods. The pipe ACL allows the current user and SYSTEM.
#pragma once

#include <functional>
#include <string>

#include "pad_bridge.h"
#include "rpc.h"

namespace inputsplit::helper {

using ControlMethodHandler =
    std::function<Json(const std::string& method, const Json& params, const PadCaller& caller)>;

bool StartControlPipe(ControlMethodHandler handler);
void StopControlPipe();

}  // namespace inputsplit::helper
