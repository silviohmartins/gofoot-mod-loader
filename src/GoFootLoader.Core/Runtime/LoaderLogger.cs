using System.Text;
using GoFootLoader.Api;

namespace GoFootLoader.Runtime;

internal static class LoaderLogger
{
    private static readonly object Sync = new();
    private static string _logPath = string.Empty;
    private static LogLevel _minLevel = LogLevel.Info;

    public static string LogPath => _logPath;

    public static void InitializeFresh(string loaderDir, LogLevel minLevel = LogLevel.Info)
    {
        string logsDir = Path.Combine(loaderDir, "logs");
        Directory.CreateDirectory(logsDir);
        _logPath = Path.Combine(logsDir, "loader.log");
        _minLevel = minLevel;

        string header = $"=== GoFoot Mod Loader Session ({DateTime.Now:yyyy-MM-dd HH:mm:ss}) ==={Environment.NewLine}";
        try
        {
            lock (Sync)
            {
                using var fs = new FileStream(_logPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
                using var writer = new StreamWriter(fs, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                writer.Write(header);
            }
        }
        catch
        {
        }
    }

    public static void AttachExisting(string logPath, LogLevel minLevel = LogLevel.Info)
    {
        _logPath = logPath;
        _minLevel = minLevel;

        try
        {
            string? dir = Path.GetDirectoryName(logPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
        }
        catch
        {
        }
    }

    public static void SetMinLevel(LogLevel minLevel)
    {
        _minLevel = minLevel;
    }

    public static IModLogger CreateModLogger(string modId) => new ScopedModLogger(modId);

    public static void Debug(string message) => Write(LogLevel.Debug, "Loader", message);
    public static void Info(string message) => Write(LogLevel.Info, "Loader", message);
    public static void Warn(string message) => Write(LogLevel.Warn, "Loader", message);

    public static void Error(string message, Exception? ex = null)
    {
        string full = FormatException(message, ex);
        Write(LogLevel.Error, "Loader", full);
    }

    internal static void Write(LogLevel level, string scope, string message)
    {
        if (level < _minLevel || string.IsNullOrEmpty(_logPath))
        {
            return;
        }

        string tag = level switch
        {
            LogLevel.Debug => "DEBUG",
            LogLevel.Info => "INFO",
            LogLevel.Warn => "WARN",
            LogLevel.Error => "ERROR",
            _ => "INFO"
        };

        string line = $"[{DateTime.Now:HH:mm:ss.fff}] [{tag}] [{scope}] {message}{Environment.NewLine}";

        try
        {
            lock (Sync)
            {
                using var fs = new FileStream(_logPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                using var writer = new StreamWriter(fs, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                writer.Write(line);
            }
        }
        catch
        {
        }
    }

    private static string FormatException(string message, Exception? ex)
    {
        if (ex == null)
        {
            return message;
        }

        var sb = new StringBuilder();
        sb.Append(message);
        Exception? cur = ex;
        while (cur != null)
        {
            sb.Append($" | {cur.GetType().FullName}: {cur.Message}{Environment.NewLine}{cur.StackTrace}");
            cur = cur.InnerException;
            if (cur != null)
            {
                sb.Append($"{Environment.NewLine}---> InnerException:");
            }
        }
        return sb.ToString();
    }

    private sealed class ScopedModLogger : IModLogger
    {
        private readonly string _scope;

        public ScopedModLogger(string scope)
        {
            _scope = string.IsNullOrWhiteSpace(scope) ? "Mod" : scope;
        }

        public void Debug(string message) => Write(LogLevel.Debug, _scope, message);
        public void Info(string message) => Write(LogLevel.Info, _scope, message);
        public void Warn(string message) => Write(LogLevel.Warn, _scope, message);
        public void Error(string message, Exception? ex = null) => Write(LogLevel.Error, _scope, FormatException(message, ex));
    }
}
