using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace VortexCompanion;

internal sealed record BatchArchive(string Path, long Length, string Hash);

internal static class BatchFiles
{
    internal static bool MatchesArchive(string path, ModUpdateTarget target) =>
        Path.GetExtension(path).ToLowerInvariant() is ".zip" or ".7z" or ".rar" &&
        Regex.IsMatch(Path.GetFileNameWithoutExtension(path),
            FormattableString.Invariant($@"(?:^|[ -]){target.NexusModId}(?:[ -]|$)"));

    public static async Task<BatchArchive> WaitForArchive(string folder, HashSet<string> existing, ModUpdateTarget target,
        CancellationToken token)
    {
        string? prior = null;
        long priorSize = -1;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var files = Directory.EnumerateFiles(folder).Where(path => !existing.Contains(path)).ToArray();
            var archives = files.Where(path => Path.GetExtension(path).ToLowerInvariant() is ".zip" or ".7z" or ".rar").ToArray();
            if (archives.Length > 1 || (archives.Length == 1 && !MatchesArchive(archives[0], target)))
                throw new InvalidOperationException("The download folder contains an unexpected new archive. No file was assigned to this mod.");
            if (archives.Length == 1 && files.Length == 1)
            {
                var path = archives[0];
                try
                {
                    if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                        throw new InvalidOperationException("The archive is a link, not a downloaded file.");
                    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                    if (path == prior && stream.Length > 0 && stream.Length == priorSize)
                        return new(path, stream.Length, Convert.ToHexString(await SHA256.HashDataAsync(stream, token)));
                    prior = path;
                    priorSize = stream.Length;
                }
                catch (IOException) { prior = null; }
            }
            else prior = null;
            await Task.Delay(800, token);
        }
    }

    public static bool HasSameBytes(BatchArchive archive, string path)
    {
        if (!Path.IsPathFullyQualified(path) ||
            !Path.GetFileName(archive.Path).Equals(Path.GetFileName(path), StringComparison.OrdinalIgnoreCase)) return false;
        try
        {
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) return false;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return stream.Length == archive.Length && Convert.ToHexString(SHA256.HashData(stream)) == archive.Hash;
        }
        catch (IOException) { return false; }
    }

    public static string? InstallOutcome(BatchArchive archive, DateTimeOffset since, HashSet<string> verifiedPaths)
    {
        var log = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Vortex", "vortex.log");
        using var stream = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        const int tailSize = 512 * 1024;
        if (stream.Length > tailSize) stream.Seek(-tailSize, SeekOrigin.End);
        using var reader = new StreamReader(stream);
        return ReadInstallOutcome(reader, archive, since, verifiedPaths);
    }

    internal static string? ReadInstallOutcome(TextReader reader, BatchArchive archive, DateTimeOffset since,
        HashSet<string> verifiedPaths)
    {
        var installIds = new HashSet<string>(StringComparer.Ordinal);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            const string mapping = " mod id for newly installed mod ";
            const string result = " finish mod install ";
            var start = line.IndexOf(mapping, StringComparison.Ordinal);
            var finish = line.IndexOf(result, StringComparison.Ordinal);
            if (start < 0 && finish < 0) continue;
            var separator = line.IndexOf(' ');
            if (separator < 0 || !DateTimeOffset.TryParse(line.AsSpan(0, separator), out var time) || time < since) continue;
            try
            {
                using var data = JsonDocument.Parse(line[(start >= 0 ? start + mapping.Length : finish + result.Length)..]);
                var json = data.RootElement;
                if (start >= 0)
                {
                    if (GetString(json, "archivePath") is { } path && GetString(json, "modId") is { } id &&
                        (verifiedPaths.Contains(path) || HasSameBytes(archive, path)))
                    {
                        verifiedPaths.Add(path);
                        installIds.Add(id);
                    }
                }
                else if (GetString(json, "id") is { } id && installIds.Contains(id))
                {
                    return GetString(json, "outcome");
                }
            }
            catch (JsonException) { /* A log line may still be arriving. */ }
        }
        return null;
    }

    private static string? GetString(JsonElement element, string key) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(key, out var property) &&
        property.ValueKind == JsonValueKind.String ? property.GetString() : null;
}
