using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace AsciiWallpaper;

/// <summary>
/// Selbst-Aktualisierung über GitHub-Releases.
/// Ablauf: neueste Release abfragen → ist sie neuer, die Datei "AsciiWallpaper.exe" daraus neben die
/// laufende .exe laden → laufende .exe in ".old" umbenennen (geht unter Windows auch im Betrieb) →
/// neue Datei an ihren Platz → neu starten. Einstellungen und Autostart bleiben, weil Ort und Name gleich bleiben.
/// </summary>
internal static class Updater
{
    // ASCIIWALLPAPER_UPDATE_URL: nur zum Testen gegen einen eigenen Server
    static readonly string LatestApi = Environment.GetEnvironmentVariable("ASCIIWALLPAPER_UPDATE_URL")
        ?? "https://api.github.com/repos/LW-ventures/ascii-wallpaper/releases/latest";
    const string AssetName = "AsciiWallpaper.exe";

    static readonly HttpClient Http = CreateClient();

    public sealed record Release(Version Version, string Tag, string Url, long Size, string? Sha256);

    public static Version Current => Normalize(typeof(Updater).Assembly.GetName().Version ?? new Version(0, 0, 0));

    static string? ExePath => Environment.ProcessPath;

    /// <summary>Nur die fertige Einzeldatei aktualisiert sich selbst, nicht der Entwicklungs-Build.</summary>
    public static bool Supported
    {
        get
        {
            if (ExePath == null) return false;
            // In einer Einzeldatei-App ist Assembly.Location leer.
#pragma warning disable IL3000
            return string.IsNullOrEmpty(typeof(Updater).Assembly.Location);
#pragma warning restore IL3000
        }
    }

    static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("AsciiWallpaper-Updater", "1"));
        c.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return c;
    }

    static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0));

    /// <summary>Reste vom letzten Update wegräumen (die alte .exe läuft dann nicht mehr).</summary>
    public static void CleanupOld()
    {
        if (ExePath == null) return;
        foreach (var f in new[] { ExePath + ".old", ExePath + ".download" })
            try { if (File.Exists(f)) File.Delete(f); } catch { }
    }

    /// <summary>Neuere Release mit passender .exe, sonst null.</summary>
    public static async Task<Release?> CheckAsync(CancellationToken ct = default)
    {
        using var resp = await Http.GetAsync(LatestApi, ct);
        if (!resp.IsSuccessStatusCode) return null;
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        var root = doc.RootElement;
        string tag = root.GetProperty("tag_name").GetString() ?? "";
        if (!Version.TryParse(tag.TrimStart('v', 'V'), out var v)) return null;
        v = Normalize(v);
        if (v <= Current) return null;
        foreach (var a in root.GetProperty("assets").EnumerateArray())
        {
            if (!string.Equals(a.GetProperty("name").GetString(), AssetName, StringComparison.OrdinalIgnoreCase)) continue;
            string? sha = a.TryGetProperty("digest", out var d) && d.GetString() is string ds && ds.StartsWith("sha256:")
                ? ds[7..] : null;
            return new Release(v, tag, a.GetProperty("browser_download_url").GetString()!, a.GetProperty("size").GetInt64(), sha);
        }
        return null;   // Release ohne einzelne .exe (z. B. nur ZIP): nicht automatisch
    }

    /// <summary>Lädt die neue .exe und tauscht sie gegen die laufende aus. true = bereit zum Neustart.</summary>
    public static async Task<bool> InstallAsync(Release r, CancellationToken ct = default)
    {
        string exe = ExePath!;
        string tmp = exe + ".download", old = exe + ".old";
        try
        {
            using (var resp = await Http.GetAsync(r.Url, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                resp.EnsureSuccessStatusCode();
                await using var src = await resp.Content.ReadAsStreamAsync(ct);
                await using var dst = File.Create(tmp);
                await src.CopyToAsync(dst, ct);
            }
            var info = new FileInfo(tmp);
            if (info.Length != r.Size) throw new IOException($"Download unvollständig ({info.Length} statt {r.Size} Bytes)");
            if (r.Sha256 != null)
            {
                await using var fs = File.OpenRead(tmp);
                string hash = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct));
                if (!hash.Equals(r.Sha256, StringComparison.OrdinalIgnoreCase)) throw new IOException("Prüfsumme stimmt nicht");
            }

            if (File.Exists(old)) File.Delete(old);
            File.Move(exe, old);
            try { File.Move(tmp, exe); }
            catch { File.Move(old, exe); throw; }   // alte Version wiederherstellen
            Log.Write($"Update {Current} → {r.Version} installiert");
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("Update", ex);
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            return false;
        }
    }

    /// <summary>Neue Version starten; sie wartet, bis diese hier beendet ist.</summary>
    public static void StartNewVersion(Version v) =>
        Process.Start(new ProcessStartInfo(ExePath!, $"--hidden --after-update {Environment.ProcessId} {v}") { UseShellExecute = false });

    /// <summary>Beim Start nach einem Update: auf das Ende der alten Version warten.</summary>
    public static void WaitForOld(string[] args)
    {
        int i = Array.IndexOf(args, "--after-update");
        if (i < 0 || i + 1 >= args.Length || !int.TryParse(args[i + 1], out int pid)) return;
        try { using var p = Process.GetProcessById(pid); p.WaitForExit(20_000); } catch { }
    }

    /// <summary>Versionstext, falls gerade aktualisiert wurde.</summary>
    public static string? JustUpdatedTo(string[] args)
    {
        int i = Array.IndexOf(args, "--after-update");
        return i >= 0 && i + 2 < args.Length ? args[i + 2] : null;
    }
}
