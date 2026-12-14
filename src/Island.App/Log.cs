// SPDX-License-Identifier: GPL-3.0-or-later
// A small log in %LOCALAPPDATA%\IlhaDinamica\log.txt, kept under 512 KB.

namespace Island.App;

static class Log
{
    const long MaxBytes = 512 * 1024;
    static readonly object Lock = new();

    public static string Path { get; } = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "IlhaDinamica", "log.txt");

    public static void Info(string message) => Write("info", message);

    public static void Error(string message, Exception? e = null) =>
        Write("error", e is null ? message : $"{message}: {e.GetType().Name}: {e.Message}\n{e.StackTrace}");

    static void Write(string level, string message)
    {
        try
        {
            lock (Lock)
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
                var info = new FileInfo(Path);
                if (info.Exists && info.Length > MaxBytes)
                    File.Move(Path, Path + ".old", overwrite: true);
                File.AppendAllText(Path, $"{DateTime.UtcNow:yyyy-MM-ddTHH:mm:ss.fffZ} {level} {message}\n");
            }
        }
        catch (IOException)
        {
            // logging must never break the island
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
