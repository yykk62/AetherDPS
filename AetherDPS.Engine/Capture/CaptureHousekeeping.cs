using System.IO.Compression;

namespace AetherDPS.Engine.Capture;

/// <summary>
/// Hält den Ordner Mitschnitte klein, seit die Vorschau immer aufzeichnet (Wunsch 18.10.2026): fertige Mitschnitte
/// werden gepackt (<c>.txt.gz</c>, etwa ein Fünftel), die ältesten fallen weg, wenn sie älter als <see cref="MaxAge"/>
/// sind oder der Ordner größer als <see cref="MaxBytes"/> wird. Der laufende Mitschnitt bleibt unberührt.
/// </summary>
public static class CaptureHousekeeping
{
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(30);
    public const long MaxBytes = 4L * 1024 * 1024 * 1024;

    public static void Tidy(string directory, string? current, DateTime? now = null)
    {
        if (!Directory.Exists(directory)) return;
        var at = now ?? DateTime.Now;
        foreach (var file in Directory.GetFiles(directory, "*.txt"))
        {
            if (current is not null && string.Equals(Path.GetFullPath(file), Path.GetFullPath(current), StringComparison.OrdinalIgnoreCase)) continue;
            try { Pack(file); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }   // noch offen (zweite Instanz), nächstes Mal
        }

        var packed = Directory.GetFiles(directory, "*.txt.gz").Select(f => new FileInfo(f)).OrderByDescending(f => f.LastWriteTime).ToList();
        long total = (current is not null && File.Exists(current) ? new FileInfo(current).Length : 0);
        foreach (var f in packed)
        {
            total += f.Length;
            if (at - f.LastWriteTime > MaxAge || total > MaxBytes)
                try { f.Delete(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private static void Pack(string file)
    {
        var target = file + ".gz";
        var temp = target + ".tmp";
        var written = File.GetLastWriteTime(file);
        using (var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
        using (var output = File.Create(temp))
        using (var gzip = new GZipStream(output, CompressionLevel.SmallestSize))
            input.CopyTo(gzip);
        File.Move(temp, target, overwrite: true);
        File.SetLastWriteTime(target, written);
        File.Delete(file);
    }
}
