#pragma once

#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>

#include <string>

namespace gofoot::ipc
{

// Waits for the .NET Diagnostics named pipe (\\.\pipe\dotnet-diagnostic-<pid>)
// to become available, polling until timeoutMs elapses or stopEvent is signaled.
bool WaitForDiagnosticPipe(DWORD pid, DWORD timeoutMs, HANDLE stopEvent, std::wstring& outPipeName, std::string& outError);

// Sends Process::ApplyStartupHook (CommandSet=0x04, CommandId=0x07) over DOTNET_IPC_V1
// with the full path to GoFootLoader.Bootstrap.dll and validates the server response.
bool SendApplyStartupHook(
    const std::wstring& pipeName,
    const std::wstring& bootstrapDllPath,
    HANDLE stopEvent,
    std::string& outDetails);

} // namespace gofoot::ipc
