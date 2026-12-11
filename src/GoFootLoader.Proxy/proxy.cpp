#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>

#include "ipc_client.h"
#include "winmm_exports.h"

#include <algorithm>
#include <cctype>
#include <cstdint>
#include <cstdio>
#include <cwctype>
#include <string>
#include <vector>

namespace
{

HMODULE g_hModule = nullptr;
HANDLE g_stopEvent = nullptr;
HANDLE g_workerThread = nullptr;

struct ProxyConfig
{
    bool enabled = true;
    std::wstring dir = L"GoFootLoader";
    DWORD waitTimeoutMs = 30000;
    DWORD startupDelayMs = 1000;
    bool iniFound = false;
};

std::string WideToUtf8(const std::wstring& wstr)
{
    if (wstr.empty())
    {
        return {};
    }
    int needed = WideCharToMultiByte(CP_UTF8, 0, wstr.data(), static_cast<int>(wstr.size()), nullptr, 0, nullptr, nullptr);
    if (needed <= 0)
    {
        return {};
    }
    std::string out(static_cast<size_t>(needed), '\0');
    WideCharToMultiByte(CP_UTF8, 0, wstr.data(), static_cast<int>(wstr.size()), out.data(), needed, nullptr, nullptr);
    return out;
}

std::wstring Utf8ToWide(const std::string& str)
{
    if (str.empty())
    {
        return {};
    }
    int needed = MultiByteToWideChar(CP_UTF8, 0, str.data(), static_cast<int>(str.size()), nullptr, 0);
    if (needed <= 0)
    {
        return {};
    }
    std::wstring out(static_cast<size_t>(needed), L'\0');
    MultiByteToWideChar(CP_UTF8, 0, str.data(), static_cast<int>(str.size()), out.data(), needed);
    return out;
}

std::string TrimAscii(const std::string& s)
{
    size_t start = 0;
    while (start < s.size() && std::isspace(static_cast<unsigned char>(s[start])))
    {
        ++start;
    }
    size_t end = s.size();
    while (end > start && std::isspace(static_cast<unsigned char>(s[end - 1])))
    {
        --end;
    }
    return s.substr(start, end - start);
}

std::string ToLowerAscii(std::string s)
{
    std::transform(s.begin(), s.end(), s.begin(), [](unsigned char c) { return static_cast<char>(std::tolower(c)); });
    return s;
}

std::wstring ToLowerWide(std::wstring s)
{
    std::transform(s.begin(), s.end(), s.begin(), [](wchar_t c) { return static_cast<wchar_t>(std::towlower(c)); });
    return s;
}

bool FileExists(const std::wstring& path)
{
    DWORD attrs = GetFileAttributesW(path.c_str());
    return attrs != INVALID_FILE_ATTRIBUTES && (attrs & FILE_ATTRIBUTE_DIRECTORY) == 0;
}

bool DirectoryExists(const std::wstring& path)
{
    DWORD attrs = GetFileAttributesW(path.c_str());
    return attrs != INVALID_FILE_ATTRIBUTES && (attrs & FILE_ATTRIBUTE_DIRECTORY) != 0;
}

bool EnsureDirectoryRecursive(const std::wstring& dirPath)
{
    if (dirPath.empty() || DirectoryExists(dirPath))
    {
        return true;
    }

    size_t pos = dirPath.find_last_of(L"\\/");
    if (pos != std::wstring::npos && pos > 0)
    {
        std::wstring parent = dirPath.substr(0, pos);
        if (parent.size() > 2 && !DirectoryExists(parent))
        {
            EnsureDirectoryRecursive(parent);
        }
    }

    return CreateDirectoryW(dirPath.c_str(), nullptr) || GetLastError() == ERROR_ALREADY_EXISTS;
}

std::wstring GetModuleDirectory(HMODULE mod)
{
    std::wstring buf(MAX_PATH, L'\0');
    while (true)
    {
        DWORD copied = GetModuleFileNameW(mod, buf.data(), static_cast<DWORD>(buf.size()));
        if (copied == 0)
        {
            return {};
        }
        if (copied < buf.size() - 1)
        {
            buf.resize(copied);
            break;
        }
        buf.resize(buf.size() * 2);
    }

    size_t slash = buf.find_last_of(L"\\/");
    return slash == std::wstring::npos ? std::wstring{} : buf.substr(0, slash);
}

bool IsPathRooted(const std::wstring& path)
{
    if (path.size() >= 2 && path[1] == L':')
    {
        return true;
    }
    if (path.size() >= 2 && ((path[0] == L'\\' && path[1] == L'\\') || (path[0] == L'/' && path[1] == L'/')))
    {
        return true;
    }
    return false;
}

std::wstring GetFullPath(const std::wstring& path)
{
    DWORD needed = GetFullPathNameW(path.c_str(), 0, nullptr, nullptr);
    if (needed == 0)
    {
        return path;
    }
    std::wstring out(needed, L'\0');
    DWORD written = GetFullPathNameW(path.c_str(), needed, out.data(), nullptr);
    if (written == 0)
    {
        return path;
    }
    out.resize(written);
    return out;
}

std::wstring CombinePath(const std::wstring& base, const std::wstring& rel)
{
    if (rel.empty())
    {
        return base;
    }
    if (IsPathRooted(rel))
    {
        return GetFullPath(rel);
    }
    if (base.empty())
    {
        return GetFullPath(rel);
    }
    std::wstring joined = base;
    if (joined.back() != L'\\' && joined.back() != L'/')
    {
        joined.push_back(L'\\');
    }
    joined += rel;
    return GetFullPath(joined);
}

bool ParseBool(const std::string& raw, bool defaultValue)
{
    std::string v = ToLowerAscii(TrimAscii(raw));
    if (v == "1" || v == "true" || v == "yes" || v == "on")
    {
        return true;
    }
    if (v == "0" || v == "false" || v == "no" || v == "off")
    {
        return false;
    }
    return defaultValue;
}

DWORD ParseDwordClamped(const std::string& raw, DWORD defaultValue, DWORD minVal, DWORD maxVal)
{
    std::string v = TrimAscii(raw);
    if (v.empty())
    {
        return defaultValue;
    }
    char* end = nullptr;
    unsigned long parsed = std::strtoul(v.c_str(), &end, 10);
    if (end == v.c_str() || *end != '\0')
    {
        return defaultValue;
    }
    if (parsed < minVal)
    {
        return minVal;
    }
    if (parsed > maxVal)
    {
        return maxVal;
    }
    return static_cast<DWORD>(parsed);
}

ProxyConfig LoadIniConfig(const std::wstring& iniPath)
{
    ProxyConfig cfg;

    HANDLE file = CreateFileW(
        iniPath.c_str(),
        GENERIC_READ,
        FILE_SHARE_READ | FILE_SHARE_WRITE,
        nullptr,
        OPEN_EXISTING,
        FILE_ATTRIBUTE_NORMAL,
        nullptr);

    if (file == INVALID_HANDLE_VALUE)
    {
        return cfg;
    }

    cfg.iniFound = true;
    LARGE_INTEGER fileSize{};
    if (!GetFileSizeEx(file, &fileSize) || fileSize.QuadPart <= 0 || fileSize.QuadPart > 64 * 1024)
    {
        CloseHandle(file);
        return cfg;
    }

    std::string content(static_cast<size_t>(fileSize.QuadPart), '\0');
    DWORD bytesRead = 0;
    bool ok = ReadFile(file, content.data(), static_cast<DWORD>(content.size()), &bytesRead, nullptr) != FALSE;
    CloseHandle(file);
    if (!ok)
    {
        return cfg;
    }
    content.resize(bytesRead);

    // Strip UTF-8 BOM if present.
    if (content.size() >= 3 &&
        static_cast<unsigned char>(content[0]) == 0xEF &&
        static_cast<unsigned char>(content[1]) == 0xBB &&
        static_cast<unsigned char>(content[2]) == 0xBF)
    {
        content.erase(0, 3);
    }

    size_t pos = 0;
    while (pos < content.size())
    {
        size_t eol = content.find('\n', pos);
        std::string line = (eol == std::string::npos)
            ? content.substr(pos)
            : content.substr(pos, eol - pos);
        pos = (eol == std::string::npos) ? content.size() : (eol + 1);

        line = TrimAscii(line);
        if (line.empty() || line[0] == ';' || line[0] == '#' || line[0] == '[')
        {
            continue;
        }

        size_t eq = line.find('=');
        if (eq == std::string::npos)
        {
            continue;
        }

        std::string key = ToLowerAscii(TrimAscii(line.substr(0, eq)));
        std::string val = TrimAscii(line.substr(eq + 1));
        if (val.size() >= 2 && val.front() == '"' && val.back() == '"')
        {
            val = val.substr(1, val.size() - 2);
        }

        if (key == "enabled")
        {
            cfg.enabled = ParseBool(val, cfg.enabled);
        }
        else if (key == "dir" && !val.empty())
        {
            cfg.dir = Utf8ToWide(val);
        }
        else if (key == "waittimeoutms")
        {
            cfg.waitTimeoutMs = ParseDwordClamped(val, cfg.waitTimeoutMs, 1000, 120000);
        }
        else if (key == "startupdelayms")
        {
            cfg.startupDelayMs = ParseDwordClamped(val, cfg.startupDelayMs, 0, 30000);
        }
    }

    return cfg;
}

class ProxyLogger
{
public:
    void Init(const std::wstring& loaderDir)
    {
        std::wstring logsDir = CombinePath(loaderDir, L"logs");
        if (!EnsureDirectoryRecursive(logsDir))
        {
            return;
        }

        logPath_ = CombinePath(logsDir, L"proxy.log");
        RotateLog(logPath_, CombinePath(logsDir, L"proxy.prev.log"));

        SYSTEMTIME st{};
        GetLocalTime(&st);
        char header[128];
        std::snprintf(
            header,
            sizeof(header),
            "=== GoFoot Mod Loader Proxy Session (%04u-%02u-%02u %02u:%02u:%02u) ===\r\n",
            st.wYear,
            st.wMonth,
            st.wDay,
            st.wHour,
            st.wMinute,
            st.wSecond);
        WriteRaw(header, true);
    }

    void Info(const std::string& msg) { WriteLine("INFO", msg); }
    void Warn(const std::string& msg) { WriteLine("WARN", msg); }
    void Error(const std::string& msg) { WriteLine("ERROR", msg); }

private:
    static void RotateLog(const std::wstring& currentPath, const std::wstring& prevPath)
    {
        WIN32_FILE_ATTRIBUTE_DATA data{};
        if (GetFileAttributesExW(currentPath.c_str(), GetFileExInfoStandard, &data) &&
            (data.nFileSizeHigh > 0 || data.nFileSizeLow > 0))
        {
            MoveFileExW(currentPath.c_str(), prevPath.c_str(), MOVEFILE_REPLACE_EXISTING);
        }
    }

    void WriteLine(const char* level, const std::string& msg)
    {
        if (logPath_.empty())
        {
            return;
        }
        SYSTEMTIME st{};
        GetLocalTime(&st);
        char prefix[64];
        std::snprintf(
            prefix,
            sizeof(prefix),
            "[%02u:%02u:%02u.%03u] [%s] [Proxy] ",
            st.wHour,
            st.wMinute,
            st.wSecond,
            st.wMilliseconds,
            level);

        std::string line = prefix + msg + "\r\n";
        WriteRaw(line, false);
    }

    void WriteRaw(const std::string& text, bool createNew)
    {
        if (logPath_.empty())
        {
            return;
        }
        HANDLE file = CreateFileW(
            logPath_.c_str(),
            createNew ? GENERIC_WRITE : FILE_APPEND_DATA,
            FILE_SHARE_READ | FILE_SHARE_WRITE,
            nullptr,
            createNew ? CREATE_ALWAYS : OPEN_ALWAYS,
            FILE_ATTRIBUTE_NORMAL,
            nullptr);
        if (file == INVALID_HANDLE_VALUE)
        {
            return;
        }
        DWORD written = 0;
        WriteFile(file, text.data(), static_cast<DWORD>(text.size()), &written, nullptr);
        CloseHandle(file);
    }

    std::wstring logPath_;
};

// Dynamic lookup keeps winmm.dll's static import table limited to kernel32.dll.
bool IsShiftHeld()
{
    using GetAsyncKeyStateFn = SHORT(WINAPI*)(int);
    HMODULE user32 = GetModuleHandleW(L"user32.dll");
    if (user32 == nullptr)
    {
        user32 = LoadLibraryW(L"user32.dll");
    }
    if (user32 == nullptr)
    {
        return false;
    }
    auto fn = reinterpret_cast<GetAsyncKeyStateFn>(GetProcAddress(user32, "GetAsyncKeyState"));
    if (fn == nullptr)
    {
        return false;
    }
    return (fn(VK_SHIFT) & 0x8000) != 0;
}

std::vector<std::wstring> TokenizeCommandLine(const wchar_t* cmdLine)
{
    std::vector<std::wstring> args;
    if (cmdLine == nullptr)
    {
        return args;
    }

    const wchar_t* p = cmdLine;
    while (*p != L'\0')
    {
        while (*p == L' ' || *p == L'\t')
        {
            ++p;
        }
        if (*p == L'\0')
        {
            break;
        }

        std::wstring arg;
        bool inQuotes = false;
        while (*p != L'\0')
        {
            if (*p == L'"')
            {
                inQuotes = !inQuotes;
                ++p;
                continue;
            }
            if (!inQuotes && (*p == L' ' || *p == L'\t'))
            {
                break;
            }
            arg.push_back(*p);
            ++p;
        }
        args.push_back(std::move(arg));
    }

    return args;
}

bool HasSafeModeCommandLineArg(std::string& outMatchedArg)
{
    std::vector<std::wstring> args = TokenizeCommandLine(GetCommandLineW());
    for (size_t i = 1; i < args.size(); ++i)
    {
        std::wstring lower = ToLowerWide(args[i]);
        if (lower == L"--no-mods" || lower == L"--safe-mode")
        {
            outMatchedArg = WideToUtf8(args[i]);
            return true;
        }
    }
    return false;
}

bool IsEnvSafeModeAlreadySet()
{
    wchar_t buf[32]{};
    DWORD len = GetEnvironmentVariableW(L"GOFOOT_LOADER_SAFE_MODE", buf, static_cast<DWORD>(sizeof(buf) / sizeof(buf[0])));
    if (len == 0 || len >= (sizeof(buf) / sizeof(buf[0])))
    {
        return false;
    }
    std::wstring val = ToLowerWide(std::wstring(buf, len));
    return val == L"1" || val == L"true";
}

DWORD WINAPI ProxyWorkerThread(LPVOID)
{
    // Evaluate Shift immediately while the user may still be holding it after clicking Play.
    const bool shiftHeldAtStart = IsShiftHeld();

    const std::wstring proxyDir = GetModuleDirectory(g_hModule);
    if (proxyDir.empty())
    {
        return 0;
    }

    const std::wstring iniPath = CombinePath(proxyDir, L"gofoot_loader.ini");
    const ProxyConfig cfg = LoadIniConfig(iniPath);
    const std::wstring loaderDir = CombinePath(proxyDir, cfg.dir);

    if (!cfg.enabled)
    {
        // Only write a log entry if the loader folder already exists, avoiding stray folders when disabled.
        if (DirectoryExists(loaderDir))
        {
            ProxyLogger log;
            log.Init(loaderDir);
            log.Info("Proxy nativo desativado via gofoot_loader.ini (enabled=0). Encerrando sem injetar.");
        }
        return 0;
    }

    ProxyLogger log;
    log.Init(loaderDir);

    const DWORD pid = GetCurrentProcessId();
    log.Info("GoFootLoader.Proxy (winmm.dll) iniciado. PID=" + std::to_string(pid));
    log.Info("ProxyDir=" + WideToUtf8(proxyDir));
    log.Info("LoaderDir=" + WideToUtf8(loaderDir) + (cfg.iniFound ? " (via gofoot_loader.ini)" : " (padrao; gofoot_loader.ini ausente)"));

    // Mark entry mode so CoreBootstrap / ModsManagerModal can report how the loader entered.
    SetEnvironmentVariableW(L"GOFOOT_LOADER_ENTRY", L"proxy");

    // Safe mode detection: Shift held, --no-mods/--safe-mode on command line, or inherited env var.
    std::string matchedArg;
    if (IsEnvSafeModeAlreadySet())
    {
        log.Warn("GOFOOT_LOADER_SAFE_MODE ja ativo no ambiente.");
    }
    else if (HasSafeModeCommandLineArg(matchedArg))
    {
        SetEnvironmentVariableW(L"GOFOOT_LOADER_SAFE_MODE", L"1");
        log.Warn("Modo Seguro ativado via linha de comando (" + matchedArg + "): GOFOOT_LOADER_SAFE_MODE=1.");
    }
    else if (shiftHeldAtStart)
    {
        SetEnvironmentVariableW(L"GOFOOT_LOADER_SAFE_MODE", L"1");
        log.Warn("Modo Seguro ativado (Shift pressionado ao iniciar): GOFOOT_LOADER_SAFE_MODE=1.");
    }

    const std::wstring bootstrapPath = CombinePath(loaderDir, L"GoFootLoader.Bootstrap.dll");
    if (!FileExists(bootstrapPath))
    {
        log.Error("GoFootLoader.Bootstrap.dll nao encontrado em: " + WideToUtf8(bootstrapPath));
        return 0;
    }

    log.Info("Aguardando pipe de diagnostico .NET (timeout=" + std::to_string(cfg.waitTimeoutMs) + " ms)...");
    std::wstring pipeName;
    std::string pipeErr;
    if (!gofoot::ipc::WaitForDiagnosticPipe(pid, cfg.waitTimeoutMs, g_stopEvent, pipeName, pipeErr))
    {
        log.Error("Pipe de diagnostico .NET nao disponivel: " + pipeErr);
        return 0;
    }
    log.Info("Pipe de diagnostico detectado: " + WideToUtf8(pipeName));

    if (cfg.startupDelayMs > 0)
    {
        log.Info("Aguardando " + std::to_string(cfg.startupDelayMs) + " ms para estabilizacao do runtime...");
        if (g_stopEvent != nullptr && WaitForSingleObject(g_stopEvent, cfg.startupDelayMs) != WAIT_TIMEOUT)
        {
            log.Info("Thread de injecao cancelada durante encerramento.");
            return 0;
        }
        if (g_stopEvent == nullptr)
        {
            Sleep(cfg.startupDelayMs);
        }
    }

    log.Info("Enviando ApplyStartupHook para: " + WideToUtf8(bootstrapPath));
    std::string ipcDetails;
    if (gofoot::ipc::SendApplyStartupHook(pipeName, bootstrapPath, g_stopEvent, ipcDetails))
    {
        log.Info("[OK] ApplyStartupHook aceito pelo runtime .NET (" + ipcDetails + ").");
    }
    else
    {
        log.Error("Falha ao enviar ApplyStartupHook: " + ipcDetails);
    }

    return 0;
}

} // namespace

BOOL WINAPI DllMain(HMODULE hModule, DWORD ulReasonForCall, LPVOID lpvReserved)
{
    if (ulReasonForCall == DLL_PROCESS_ATTACH)
    {
        // Nao chamar DisableThreadLibraryCalls com CRT estatica (/MT):
        // a CRT depende de DLL_THREAD_ATTACH/DETACH para inicializar e limpar dados por thread.
        g_hModule = hModule;
        g_stopEvent = CreateEventW(nullptr, TRUE, FALSE, nullptr);
        g_workerThread = CreateThread(nullptr, 0, ProxyWorkerThread, nullptr, 0, nullptr);
    }
    else if (ulReasonForCall == DLL_PROCESS_DETACH)
    {
        // Only synchronize on explicit FreeLibrary (lpvReserved == nullptr); never block on process exit.
        if (lpvReserved == nullptr)
        {
            if (g_stopEvent != nullptr)
            {
                SetEvent(g_stopEvent);
            }
            if (g_workerThread != nullptr)
            {
                WaitForSingleObject(g_workerThread, 1500);
                CloseHandle(g_workerThread);
                g_workerThread = nullptr;
            }
            if (g_stopEvent != nullptr)
            {
                CloseHandle(g_stopEvent);
                g_stopEvent = nullptr;
            }
        }
    }
    return TRUE;
}
