using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace OSRSLauncher.Services;

public sealed record ImportedCredentials(string CharacterId, string SessionId, string DisplayName);

/// <summary>
/// Reads ~/.runelite/credentials.properties, which RuneLite writes on startup when it is
/// launched by the Jagex Launcher with the --insecure-write-credentials client argument.
/// </summary>
public sealed class CredentialsImporter : IDisposable
{
    public static string RuneLiteDirectory { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".runelite");

    public static string CredentialsFile { get; } = Path.Combine(RuneLiteDirectory, "credentials.properties");

    private FileSystemWatcher? _watcher;
    private Timer? _debounce;

    /// <summary>Raised (on a background thread) when credentials.properties appears or changes.</summary>
    public event Action? CredentialsFileChanged;

    public void StartWatching()
    {
        if (_watcher != null || !Directory.Exists(RuneLiteDirectory)) return;

        _debounce = new Timer(_ => CredentialsFileChanged?.Invoke(), null, Timeout.Infinite, Timeout.Infinite);
        _watcher = new FileSystemWatcher(RuneLiteDirectory, "credentials.properties")
        {
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
        };
        FileSystemEventHandler handler = (_, _) => _debounce.Change(750, Timeout.Infinite);
        _watcher.Created += handler;
        _watcher.Changed += handler;
        _watcher.Renamed += (s, e) => handler(s, e);
        _watcher.EnableRaisingEvents = true;
    }

    /// <summary>
    /// Reads the credentials file if present. Retries briefly, since RuneLite may still be writing it.
    /// Returns null if there is no file.
    /// </summary>
    public static async Task<ImportedCredentials?> ReadAsync()
    {
        for (int attempt = 0; attempt < 10; attempt++)
        {
            if (!File.Exists(CredentialsFile)) return null;
            try
            {
                var text = await File.ReadAllTextAsync(CredentialsFile);
                var props = ParseProperties(text);
                if (props.TryGetValue("JX_CHARACTER_ID", out var charId) && charId.Length > 0 &&
                    props.TryGetValue("JX_SESSION_ID", out var session) && session.Length > 0)
                {
                    props.TryGetValue("JX_DISPLAY_NAME", out var name);
                    return new ImportedCredentials(charId, session, string.IsNullOrEmpty(name) ? charId : name);
                }
            }
            catch (IOException) { /* file locked mid-write, retry */ }
            await Task.Delay(200);
        }
        throw new InvalidDataException("credentials.properties does not contain JX_CHARACTER_ID and JX_SESSION_ID.");
    }

    /// <summary>
    /// Deletes credentials.properties from ~/.runelite. It holds a live login session in plain text, and RuneLite
    /// reads it on startup, which could log a launched client into the wrong account.
    /// </summary>
    public static void DeleteFile()
    {
        if (File.Exists(CredentialsFile)) File.Delete(CredentialsFile);
    }

    /// <summary>Minimal java.util.Properties parser: key=value or key:value, # and ! comments, backslash escapes.</summary>
    private static Dictionary<string, string> ParseProperties(string text)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line[0] is '#' or '!') continue;

            int sep = -1;
            for (int i = 0; i < line.Length; i++)
            {
                if (line[i] == '\\') { i++; continue; }
                if (line[i] is '=' or ':') { sep = i; break; }
            }
            if (sep < 0) continue;

            result[Unescape(line[..sep].Trim())] = Unescape(line[(sep + 1)..].Trim());
        }
        return result;
    }

    private static string Unescape(string s)
    {
        if (!s.Contains('\\')) return s;
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] != '\\' || i + 1 >= s.Length) { sb.Append(s[i]); continue; }
            char c = s[++i];
            switch (c)
            {
                case 't': sb.Append('\t'); break;
                case 'n': sb.Append('\n'); break;
                case 'r': sb.Append('\r'); break;
                case 'f': sb.Append('\f'); break;
                case 'u' when i + 4 < s.Length:
                    sb.Append((char)Convert.ToInt32(s.Substring(i + 1, 4), 16));
                    i += 4;
                    break;
                default: sb.Append(c); break;
            }
        }
        return sb.ToString();
    }

    public void Dispose()
    {
        _watcher?.Dispose();
        _debounce?.Dispose();
    }
}
