namespace Win11Docker;

/// <summary>Tiny file logger. Keeps the last run only; safe to call from any thread.</summary>
internal static class Log
{
    private static readonly object Gate = new();
    private static StreamWriter? _writer;

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Win11Docker", "dock.log");

    public static void Init(string? path = null)
    {
        lock (Gate)
        {
            try
            {
                path ??= DefaultPath;
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
                _writer = new StreamWriter(new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read))
                {
                    AutoFlush = true,
                };
            }
            catch
            {
                _writer = null; // logging must never stop the app
            }
        }
    }

    public static void Write(string message)
    {
        lock (Gate)
        {
            try
            {
                _writer?.WriteLine($"{DateTime.Now:HH:mm:ss.fff} {message}");
            }
            catch
            {
                // ignore
            }
        }
    }
}
