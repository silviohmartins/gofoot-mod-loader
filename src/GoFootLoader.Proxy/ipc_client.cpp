#include "ipc_client.h"

#include <cstdint>
#include <cstdio>
#include <cstring>
#include <vector>

namespace gofoot::ipc
{
namespace
{

constexpr char kIpcMagic[14] = { 'D', 'O', 'T', 'N', 'E', 'T', '_', 'I', 'P', 'C', '_', 'V', '1', '\0' };
constexpr uint8_t kCommandSetProcess = 0x04;
constexpr uint8_t kCommandIdApplyStartupHook = 0x07;
constexpr uint8_t kCommandSetServer = 0xFF;
constexpr uint8_t kResponseOk = 0x00;
constexpr uint8_t kResponseError = 0xFF;

#pragma pack(push, 1)
struct IpcHeader
{
    char magic[14];
    uint16_t size;
    uint8_t commandSet;
    uint8_t commandId;
    uint16_t reserved;
};
#pragma pack(pop)

static_assert(sizeof(IpcHeader) == 20, "DOTNET_IPC_V1 header must be exactly 20 bytes");

bool SleepInterruptible(HANDLE stopEvent, DWORD ms)
{
    if (stopEvent == nullptr)
    {
        Sleep(ms);
        return true;
    }
    return WaitForSingleObject(stopEvent, ms) == WAIT_TIMEOUT;
}

bool WriteAll(HANDLE handle, const uint8_t* data, size_t length, DWORD& outError)
{
    size_t offset = 0;
    while (offset < length)
    {
        DWORD chunk = static_cast<DWORD>(length - offset);
        DWORD written = 0;
        if (!WriteFile(handle, data + offset, chunk, &written, nullptr))
        {
            outError = GetLastError();
            return false;
        }
        if (written == 0)
        {
            outError = ERROR_WRITE_FAULT;
            return false;
        }
        offset += written;
    }
    return true;
}

bool ReadAll(HANDLE handle, uint8_t* buffer, size_t length, DWORD& outError)
{
    size_t offset = 0;
    while (offset < length)
    {
        DWORD chunk = static_cast<DWORD>(length - offset);
        DWORD read = 0;
        if (!ReadFile(handle, buffer + offset, chunk, &read, nullptr))
        {
            outError = GetLastError();
            return false;
        }
        if (read == 0)
        {
            outError = ERROR_HANDLE_EOF;
            return false;
        }
        offset += read;
    }
    return true;
}

std::string WideToUtf8(const wchar_t* wstr, size_t len)
{
    if (wstr == nullptr || len == 0)
    {
        return {};
    }
    int needed = WideCharToMultiByte(CP_UTF8, 0, wstr, static_cast<int>(len), nullptr, 0, nullptr, nullptr);
    if (needed <= 0)
    {
        return {};
    }
    std::string out(static_cast<size_t>(needed), '\0');
    WideCharToMultiByte(CP_UTF8, 0, wstr, static_cast<int>(len), out.data(), needed, nullptr, nullptr);
    return out;
}

bool BuildApplyStartupHookMessage(const std::wstring& bootstrapDllPath, std::vector<uint8_t>& outPacket, std::string& outError)
{
    if (bootstrapDllPath.empty())
    {
        outError = "Caminho de GoFootLoader.Bootstrap.dll esta vazio.";
        return false;
    }

    const size_t charCount = bootstrapDllPath.size() + 1; // includes null terminator
    const size_t payloadBytes = sizeof(uint32_t) + (charCount * sizeof(wchar_t));
    const size_t totalBytes = sizeof(IpcHeader) + payloadBytes;
    if (totalBytes > 0xFFFF)
    {
        outError = "Caminho de GoFootLoader.Bootstrap.dll excede o limite do protocolo IPC.";
        return false;
    }

    outPacket.resize(totalBytes);
    IpcHeader header{};
    std::memcpy(header.magic, kIpcMagic, sizeof(kIpcMagic));
    header.size = static_cast<uint16_t>(totalBytes);
    header.commandSet = kCommandSetProcess;
    header.commandId = kCommandIdApplyStartupHook;
    header.reserved = 0;

    std::memcpy(outPacket.data(), &header, sizeof(IpcHeader));

    const uint32_t count32 = static_cast<uint32_t>(charCount);
    std::memcpy(outPacket.data() + sizeof(IpcHeader), &count32, sizeof(uint32_t));
    std::memcpy(
        outPacket.data() + sizeof(IpcHeader) + sizeof(uint32_t),
        bootstrapDllPath.c_str(),
        charCount * sizeof(wchar_t));

    return true;
}

bool TrySendOnce(const std::wstring& pipeName, const std::vector<uint8_t>& packet, std::string& outDetails, bool& outRetryable)
{
    outRetryable = false;

    HANDLE pipe = CreateFileW(
        pipeName.c_str(),
        GENERIC_READ | GENERIC_WRITE,
        0,
        nullptr,
        OPEN_EXISTING,
        0,
        nullptr);

    if (pipe == INVALID_HANDLE_VALUE)
    {
        DWORD err = GetLastError();
        outRetryable = (err == ERROR_PIPE_BUSY || err == ERROR_FILE_NOT_FOUND);
        char buf[160];
        std::snprintf(buf, sizeof(buf), "CreateFileW no pipe falhou (Win32=%lu)", static_cast<unsigned long>(err));
        outDetails = buf;
        return false;
    }

    DWORD ioErr = 0;
    if (!WriteAll(pipe, packet.data(), packet.size(), ioErr))
    {
        CloseHandle(pipe);
        outRetryable = true;
        char buf[160];
        std::snprintf(buf, sizeof(buf), "WriteFile no pipe falhou (Win32=%lu)", static_cast<unsigned long>(ioErr));
        outDetails = buf;
        return false;
    }

    IpcHeader respHeader{};
    if (!ReadAll(pipe, reinterpret_cast<uint8_t*>(&respHeader), sizeof(IpcHeader), ioErr))
    {
        CloseHandle(pipe);
        // A requisicao ja foi escrita por completo no pipe: nunca reenviar para evitar execucao duplicada.
        outRetryable = false;
        char buf[224];
        std::snprintf(
            buf,
            sizeof(buf),
            "Resposta IPC nao recebida (ReadFile do cabecalho falhou, Win32=%lu); o hook pode ter sido aplicado — verifique loader.log",
            static_cast<unsigned long>(ioErr));
        outDetails = buf;
        return false;
    }

    if (std::memcmp(respHeader.magic, kIpcMagic, sizeof(kIpcMagic)) != 0 || respHeader.size < sizeof(IpcHeader))
    {
        CloseHandle(pipe);
        outRetryable = false;
        char buf[224];
        std::snprintf(
            buf,
            sizeof(buf),
            "Resposta IPC invalida (size=%u, cmdSet=0x%02X, cmdId=0x%02X); o hook pode ter sido aplicado — verifique loader.log",
            static_cast<unsigned>(respHeader.size),
            static_cast<unsigned>(respHeader.commandSet),
            static_cast<unsigned>(respHeader.commandId));
        outDetails = buf;
        return false;
    }

    const size_t respPayloadSize = static_cast<size_t>(respHeader.size) - sizeof(IpcHeader);
    std::vector<uint8_t> respPayload(respPayloadSize);
    if (respPayloadSize > 0 && !ReadAll(pipe, respPayload.data(), respPayloadSize, ioErr))
    {
        CloseHandle(pipe);
        outRetryable = false;
        char buf[224];
        std::snprintf(
            buf,
            sizeof(buf),
            "Resposta IPC incompleta (ReadFile do payload falhou, Win32=%lu); o hook pode ter sido aplicado — verifique loader.log",
            static_cast<unsigned long>(ioErr));
        outDetails = buf;
        return false;
    }

    CloseHandle(pipe);

    if (respHeader.commandSet == kCommandSetServer && respHeader.commandId == kResponseOk)
    {
        outDetails = "Server OK (0xFF/0x00)";
        return true;
    }

    if (respHeader.commandSet == kCommandSetServer && respHeader.commandId == kResponseError)
    {
        uint32_t hr = 0;
        if (respPayload.size() >= sizeof(uint32_t))
        {
            std::memcpy(&hr, respPayload.data(), sizeof(uint32_t));
        }

        std::string extraMsg;
        if (respPayload.size() >= sizeof(uint32_t) * 2)
        {
            uint32_t msgChars = 0;
            std::memcpy(&msgChars, respPayload.data() + sizeof(uint32_t), sizeof(uint32_t));
            const size_t msgBytes = static_cast<size_t>(msgChars) * sizeof(wchar_t);
            if (msgChars > 0 && (sizeof(uint32_t) * 2 + msgBytes) <= respPayload.size())
            {
                const auto* wptr = reinterpret_cast<const wchar_t*>(respPayload.data() + sizeof(uint32_t) * 2);
                size_t actualLen = msgChars;
                if (actualLen > 0 && wptr[actualLen - 1] == L'\0')
                {
                    --actualLen;
                }
                extraMsg = WideToUtf8(wptr, actualLen);
            }
        }

        char buf[256];
        if (!extraMsg.empty())
        {
            std::snprintf(buf, sizeof(buf), "Server Error (HRESULT=0x%08lX): %s", static_cast<unsigned long>(hr), extraMsg.c_str());
        }
        else
        {
            std::snprintf(buf, sizeof(buf), "Server Error (HRESULT=0x%08lX)", static_cast<unsigned long>(hr));
        }
        outDetails = buf;
        return false;
    }

    char buf[160];
    std::snprintf(
        buf,
        sizeof(buf),
        "Resposta IPC inesperada (cmdSet=0x%02X, cmdId=0x%02X, payload=%zu bytes)",
        static_cast<unsigned>(respHeader.commandSet),
        static_cast<unsigned>(respHeader.commandId),
        respPayloadSize);
    outDetails = buf;
    return false;
}

} // namespace

bool WaitForDiagnosticPipe(DWORD pid, DWORD timeoutMs, HANDLE stopEvent, std::wstring& outPipeName, std::string& outError)
{
    wchar_t pipeBuf[128];
    std::swprintf(pipeBuf, sizeof(pipeBuf) / sizeof(pipeBuf[0]), L"\\\\.\\pipe\\dotnet-diagnostic-%lu", static_cast<unsigned long>(pid));
    outPipeName = pipeBuf;

    const ULONGLONG deadline = GetTickCount64() + timeoutMs;
    while (true)
    {
        if (stopEvent != nullptr && WaitForSingleObject(stopEvent, 0) != WAIT_TIMEOUT)
        {
            outError = "Aguarde cancelado durante encerramento da DLL.";
            return false;
        }

        if (WaitNamedPipeW(outPipeName.c_str(), 200))
        {
            return true;
        }

        DWORD err = GetLastError();
        if (err != ERROR_FILE_NOT_FOUND && err != ERROR_SEM_TIMEOUT && err != ERROR_PIPE_BUSY)
        {
            char buf[160];
            std::snprintf(buf, sizeof(buf), "WaitNamedPipeW falhou com erro Win32=%lu", static_cast<unsigned long>(err));
            outError = buf;
            return false;
        }

        if (GetTickCount64() >= deadline)
        {
            char buf[160];
            std::snprintf(
                buf,
                sizeof(buf),
                "Tempo esgotado (%lu ms) aguardando pipe de diagnostico .NET (ultimo Win32=%lu).",
                static_cast<unsigned long>(timeoutMs),
                static_cast<unsigned long>(err));
            outError = buf;
            return false;
        }

        if (!SleepInterruptible(stopEvent, 150))
        {
            outError = "Aguarde cancelado durante encerramento da DLL.";
            return false;
        }
    }
}

bool SendApplyStartupHook(
    const std::wstring& pipeName,
    const std::wstring& bootstrapDllPath,
    HANDLE stopEvent,
    std::string& outDetails)
{
    std::vector<uint8_t> packet;
    if (!BuildApplyStartupHookMessage(bootstrapDllPath, packet, outDetails))
    {
        return false;
    }

    constexpr int kMaxAttempts = 3;
    for (int attempt = 1; attempt <= kMaxAttempts; ++attempt)
    {
        bool retryable = false;
        if (TrySendOnce(pipeName, packet, outDetails, retryable))
        {
            return true;
        }

        if (!retryable || attempt == kMaxAttempts)
        {
            return false;
        }

        WaitNamedPipeW(pipeName.c_str(), 500);
        if (!SleepInterruptible(stopEvent, 500))
        {
            outDetails = "Envio cancelado durante encerramento da DLL.";
            return false;
        }
    }

    return false;
}

} // namespace gofoot::ipc
