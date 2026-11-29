using System.IO;
using System.Globalization;
using System.Text.RegularExpressions;

namespace VortexCompanion;

internal static class VortexHandoff
{
    private const string DownloadMarker = " [RENDERER] start download mod ";
    private static readonly Regex NexusId = new(
        @"nxm://cyberpunk2077/mods/([1-9][0-9]*)/files/[1-9][0-9]*(?=[?""\s]|$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static bool Received(DateTimeOffset since, long modId)
    {
        var log = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Vortex", "vortex.log");
        using var file = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        const int tail = 512 * 1024;
        if (file.Length > tail) file.Seek(-tail, SeekOrigin.End);
        using var reader = new StreamReader(file);
        return Received(reader, since, modId);
    }

    internal static bool Received(TextReader reader, DateTimeOffset since, long modId)
    {
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var marker = line.IndexOf(DownloadMarker, StringComparison.Ordinal);
            var endOfTime = line.IndexOf(' ');
            if (marker < 0 || endOfTime < 0 ||
                !DateTimeOffset.TryParse(line.AsSpan(0, endOfTime), CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var time) || time < since) continue;
            // Use only the mod ID. Never retain or display the NXM query string.
            var match = NexusId.Match(line, marker + DownloadMarker.Length);
            if (match.Success && long.TryParse(match.Groups[1].Value, out var id) && id == modId) return true;
        }
        return false;
    }
}
