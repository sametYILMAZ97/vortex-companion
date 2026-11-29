using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace VortexCompanion;

internal enum CachedUpdate { Candidate, ManualReview, NotIndicated, Unknown }

internal sealed record ModReportRow(string Name, string Installed, CachedUpdate Update, string Candidate,
    DateTimeOffset? CheckedAt, string Compatibility, string Evidence, ModUpdateTarget? Target);

internal sealed record ModUpdateTarget(string InstanceId, string Name, string Installed, string Candidate, long NexusModId, long NexusFileId);

internal sealed record ModReport(string Patch, string Build, IReadOnlyList<ModReportRow> Mods, int Collections,
    string BackupName, DateTime BackupTimeUtc)
{
    public static ModReport Read(string? backupPath = null)
    {
        const string game = "cyberpunk2077";
        var backup = backupPath is null ? FindAutomaticBackup() : new FileInfo(backupPath);
        DateTime updated = backup.LastWriteTimeUtc;
        // Don't open the live LevelDB. Vortex owns the database and locks parts
        // of it while running; the JSON backup is its readable snapshot.
        using var json = ReadBackup(backup.FullName);
        backup.Refresh();
        if (updated != backup.LastWriteTimeUtc)
            throw new IOException("Vortex replaced the backup while it was being opened. Try again.");
        var root = json.RootElement;
        var persistentMods = Get(Get(root, "persistent"), "mods");
        if (persistentMods.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("The selected JSON does not contain a Vortex mod inventory.");
        var mods = Get(persistentMods, game);
        if (mods.ValueKind is not (JsonValueKind.Object or JsonValueKind.Undefined))
            throw new InvalidDataException("The Cyberpunk 2077 inventory in this backup is not supported.");
        var discovery = Get(Get(Get(root, "settings"), "gameMode"), "discovered");
        var path = Scalar(Get(Get(discovery, game), "path"));
        var exe = path is null ? null : Path.Combine(path, "bin", "x64", "Cyberpunk2077.exe");
        var version = File.Exists(exe) ? FileVersionInfo.GetVersionInfo(exe!) : null;
        var patch = version?.ProductVersion ?? "Unknown";
        var build = version?.FileVersion ?? "Unknown";

        var rows = new List<ModReportRow>();
        var collections = 0;
        IEnumerable<JsonProperty> entries = mods.ValueKind == JsonValueKind.Object
            ? mods.EnumerateObject() : Enumerable.Empty<JsonProperty>();
        foreach (var mod in entries)
        {
            var attributes = Get(mod.Value, "attributes");
            string? Attr(string name) => Scalar(Get(attributes, name));
            if (Scalar(Get(mod.Value, "state")) != "installed") continue;
            if (Scalar(Get(mod.Value, "type")) == "collection")
            {
                collections++;
                continue;
            }

            var name = Attr("customFileName") ?? Attr("logicalFileName") ?? Attr("name") ?? mod.Name;
            var installed = Attr("version");
            var candidate = Attr("newestVersion");
            var file = Attr("fileId");
            var newestFile = Attr("newestFileId");
            var update = ClassifyUpdate(Attr("source"), file, newestFile, installed, candidate);
            var timestamp = long.TryParse(Attr("lastUpdateTime"), out var ms) && ms is > 0 and <= 253402300799999
                ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : (DateTimeOffset?)null;
            var evidence = CompatibilityEvidence(patch, Attr("source"), Attr("modId"), installed);
            var target = update == CachedUpdate.Candidate && Attr("source") == "nexus" &&
                installed is { Length: > 0 } && candidate is { Length: > 0 } &&
                long.TryParse(Attr("modId"), out var modId) && modId > 0 &&
                long.TryParse(newestFile, out var fileId) && fileId > 0
                    ? new ModUpdateTarget(mod.Name, name, installed, candidate, modId, fileId) : null;
            rows.Add(new(name, installed ?? "Unknown", update, update switch
            {
                CachedUpdate.Candidate => candidate ?? $"File {newestFile} (version unknown)",
                CachedUpdate.ManualReview when candidate != installed => candidate ?? "—",
                _ => "—",
            }, timestamp, evidence is null ? "Unknown" : "Confirmed (patch only)", evidence ?? "—", target));
        }

        return new(patch, build, rows.OrderBy(row => row.Update)
            .ThenBy(row => row.Name, StringComparer.OrdinalIgnoreCase).ToArray(), collections, backup.Name, updated);
    }

    private static FileInfo FindAutomaticBackup()
    {
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Vortex", "temp", "state_backups_full");
        return new[] { "hourly.json", "startup.json" }
            .Select(name => new FileInfo(Path.Combine(directory, name)))
            .Where(file => file.Exists)
            .MaxBy(file => file.LastWriteTimeUtc)
            ?? throw new FileNotFoundException("No automatic Vortex backup found. Use Open backup file… to select a backup.");
    }

    internal static bool BackupConfirmsInstall(ModUpdateTarget target, DateTime requestedUtc)
    {
        try
        {
            var backup = FindAutomaticBackup();
            if (backup.LastWriteTimeUtc < requestedUtc) return false;
            using var json = ReadBackup(backup.FullName);
            var mods = Get(Get(Get(json.RootElement, "persistent"), "mods"), "cyberpunk2077");
            var mod = Get(mods, target.InstanceId);
            var attributes = Get(mod, "attributes");
            return Scalar(Get(mod, "state")) == "installed" &&
                Scalar(Get(attributes, "source")) == "nexus" &&
                long.TryParse(Scalar(Get(attributes, "modId")), out var modId) && modId == target.NexusModId &&
                long.TryParse(Scalar(Get(attributes, "fileId")), out var fileId) && fileId == target.NexusFileId &&
                Scalar(Get(attributes, "version")) == target.Candidate;
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static JsonDocument ReadBackup(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return JsonDocument.Parse(stream);
    }

    private static CachedUpdate ClassifyUpdate(string? source, string? file, string? newestFile, string? installed, string? candidate)
    {
        if (string.IsNullOrEmpty(source)) return CachedUpdate.Unknown;
        if (newestFile == "unknown") return CachedUpdate.ManualReview;
        if (file is not null && newestFile is not null)
            return file == newestFile ? CachedUpdate.NotIndicated : CachedUpdate.Candidate;
        if (installed is null || candidate is null) return CachedUpdate.Unknown;
        return installed == candidate ? CachedUpdate.NotIndicated : CachedUpdate.ManualReview;
    }

    // Exact installed releases whose published documentation was checked.
    // This is evidence of patch support, not a dependency or runtime check.
    private static string? CompatibilityEvidence(string patch, string? source, string? nexusMod, string? installed) =>
        (patch, source, nexusMod, installed) switch
        {
            ("2.5", "nexus", "4198", "1.28.11") => "https://github.com/psiberx/cp2077-archive-xl/tree/v1.28.11",
            ("2.5", "nexus", "4197", "1.12.2") => "https://github.com/psiberx/cp2077-tweak-xl/tree/v1.12.2",
            ("2.5", "nexus", "2380", "1.31.0") => "https://github.com/wopss/RED4ext/releases/tag/v1.31.0",
            ("2.5", "nexus", "1511", "0.5.32") => "https://github.com/jac3km4/redscript/releases/tag/v0.5.32",
            ("2.5", "nexus", "7780", "1.21.4") => "https://github.com/psiberx/cp2077-codeware/tree/v1.21.4",
            _ => null,
        };

    private static JsonElement Get(JsonElement element, string key) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(key, out var value) ? value : default;

    private static string? Scalar(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number => value.GetRawText(),
        _ => null,
    };
}
