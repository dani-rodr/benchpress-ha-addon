namespace BenchpressNotify.Shared;

public enum LogLevel { Debug, Info, Warning, Error }

/// <summary>Timestamped console lines for the add-on log. Never pass tokens or free text from Benchpress.</summary>
public static class Log
{
    public static LogLevel MinLevel { get; set; } = LogLevel.Info;

    public static void Debug(string msg) => Write(LogLevel.Debug, msg);
    public static void Info(string msg) => Write(LogLevel.Info, msg);
    public static void Warn(string msg) => Write(LogLevel.Warning, msg);
    public static void Error(string msg) => Write(LogLevel.Error, msg);

    public static LogLevel Parse(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "debug" => LogLevel.Debug,
        "warning" or "warn" => LogLevel.Warning,
        "error" => LogLevel.Error,
        _ => LogLevel.Info,
    };

    private static readonly Lock Gate = new();

    private static void Write(LogLevel level, string msg)
    {
        if (level < MinLevel)
        {
            return;
        }
        var tag = level switch
        {
            LogLevel.Debug => "DEBUG",
            LogLevel.Warning => "WARN ",
            LogLevel.Error => "ERROR",
            _ => "INFO ",
        };
        lock (Gate)
        {
            Console.Out.WriteLine($"{DateTime.Now:yyyy-MM-ddTHH:mm:ss} {tag} {msg}");
            Console.Out.Flush();
        }
    }
}
