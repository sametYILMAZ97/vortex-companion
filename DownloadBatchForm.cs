using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace VortexCompanion;

internal sealed class DownloadBatchForm : CompanionWindow
{
    private sealed class Item(ModUpdateTarget target)
    {
        public ModUpdateTarget Target { get; } = target;
        public BatchArchive? Archive { get; set; }
        public string Download { get; set; } = "Not started";
        public string Install { get; set; } = "Not started";
        public string Detail { get; set; } = "";
    }

    private readonly Item[] items;
    private readonly DataGridView results = new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false,
        AllowUserToDeleteRows = false, RowHeadersVisible = false,
        ClipboardCopyMode = DataGridViewClipboardCopyMode.EnableAlwaysIncludeHeaderText,
        AccessibleName = "Batch results",
    };
    private readonly Label status = new() { AutoSize = true, MaximumSize = new(930, 0), Padding = new Padding(6) };
    private readonly Button download = new() { Text = "Download selected updates…", AutoSize = true };
    private readonly Button install = new() { AutoSize = true };
    private readonly Button stop = new() { Text = "Stop batch", AutoSize = true };
    private CancellationTokenSource? running;
    private string guidance = "";

    public DownloadBatchForm(IReadOnlyList<ModUpdateTarget> targets)
    {
        items = targets.Select(target => new Item(target)).ToArray();
        Text = "Download first, install later";
        ClientSize = new(980, 510);
        MinimumSize = new(700, 350);
        foreach (var (name, width) in new[] { ("Mod", 210), ("Version", 125), ("Nexus file ID", 95),
            ("Download", 115), ("Install", 120), ("Archive", 240), ("Details", 330) })
            results.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = name, Width = width, SortMode = DataGridViewColumnSortMode.NotSortable });
        foreach (var entry in items)
            results.Rows.Add(entry.Target.Name, $"{entry.Target.Installed} → {entry.Target.Candidate}",
                entry.Target.NexusFileId, entry.Download, entry.Install, "", "");

        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
        var export = new Button { Text = "Save results…", AutoSize = true };
        export.Click += (_, _) => ExportResults("download-install-results.csv", GridRows(results));
        actions.Controls.AddRange([download, install, stop, export]);
        var layout = new TableLayoutPanel { ColumnCount = 1, RowCount = 3, Dock = DockStyle.Fill };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(status, 0, 0);
        layout.Controls.Add(results, 0, 1);
        layout.Controls.Add(actions, 0, 2);
        Controls.Add(layout);

        download.Click += async (_, _) =>
        {
            using var picker = new FolderBrowserDialog
            {
                Description = "Select the empty folder configured as your browser's download location.",
                UseDescriptionForTitle = true,
            };
            if (picker.ShowDialog(this) == DialogResult.OK)
                await RunAsync(token => DownloadAsync(picker.SelectedPath, token));
        };
        install.Click += async (_, _) => await RunAsync(InstallAsync);
        stop.Click += (_, _) => running?.Cancel();
        FormClosing += (_, args) =>
        {
            if (running is null) return;
            running.Cancel();
            args.Cancel = true;
        };
        RefreshStatus("Set your browser to save directly into a dedicated empty folder. Do not download other files into it during the batch.");
    }

    private static bool IsReady(Item item) => item.Archive is not null && item.Install == "Not started";

    private async Task DownloadAsync(string folder, CancellationToken token)
    {
        if (Directory.EnumerateFileSystemEntries(folder).Any())
            throw new InvalidOperationException("Choose an empty folder dedicated to this batch. Configure the browser to save to that same folder.");
        foreach (var entry in items.Where(entry => entry.Download == "Not started"))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var preview = await Task.Run(() => VortexMods.PreviewModUpdate(entry.Target), token);
                if (preview.AlreadyInstalled)
                {
                    entry.Download = "Not needed";
                    entry.Install = "Already installed";
                    RefreshStatus();
                    continue;
                }
                var existing = Directory.EnumerateFiles(folder).ToHashSet(StringComparer.OrdinalIgnoreCase);
                entry.Download = "Waiting";
                RefreshStatus($"Downloading {entry.Target.Name}. Leave the Nexus tab on the matching file page.");
                NexusDownload.OpenManualFilePage(entry.Target);
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(token);
                wait.CancelAfter(TimeSpan.FromMinutes(20));
                var clicked = await Task.Run(() => NexusDownload.TryStartFreeDownload(entry.Target, wait.Token, manual: true), wait.Token);
                if (!clicked) RefreshStatus("Use Slow download on the matching Nexus page if the companion did not find it.");
                entry.Archive = await BatchFiles.WaitForArchive(folder, existing, entry.Target, wait.Token);
                entry.Download = "Downloaded";
                entry.Detail = "Manual archive saved. No Vortex install requested.";
                RefreshStatus();
            }
            catch (Exception error) when (IsBatchError(error))
            {
                entry.Download = "Not confirmed";
                entry.Detail = Explain(error, token);
                throw;
            }
        }
        RefreshStatus("Download phase finished. Review compatibility before clicking Install downloaded batch. Vortex may ask about replacement or installer options.");
    }

    private async Task InstallAsync(CancellationToken token)
    {
        foreach (var entry in items.Where(IsReady))
        {
            token.ThrowIfCancellationRequested();
            var archive = entry.Archive!;
            try
            {
                if (!await Task.Run(() => BatchFiles.HasSameBytes(archive, archive.Path), token))
                    throw new IOException("The downloaded archive is missing, locked, or no longer matches the staged file.");
                var preview = await Task.Run(() => VortexMods.PreviewModUpdate(entry.Target), token);
                if (preview.AlreadyInstalled)
                {
                    entry.Install = "Already installed";
                    entry.Detail = "Vortex already shows the requested version. No install requested.";
                    RefreshStatus();
                    continue;
                }
                entry.Install = "Waiting";
                RefreshStatus($"Installing {entry.Target.Name}. Complete any Vortex prompts.");
                var since = DateTimeOffset.UtcNow;
                await Task.Run(() => VortexMods.SubmitBatchArchive(archive.Path, token), token);
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(token);
                wait.CancelAfter(TimeSpan.FromMinutes(20));
                var verifiedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                string? outcome;
                while ((outcome = await Task.Run(() => BatchFiles.InstallOutcome(archive, since, verifiedPaths), wait.Token)) is null)
                    await Task.Delay(1500, wait.Token);
                if (outcome != "success")
                    throw new InvalidOperationException($"Vortex reported the install outcome as {outcome}.");
                entry.Install = "Installed";
                entry.Detail = "Vortex logged a successful install for this archive. Check active version and deployment in Vortex.";
                RefreshStatus();
            }
            catch (Exception error) when (IsBatchError(error))
            {
                entry.Install = "Not confirmed";
                entry.Detail = Explain(error, token);
                throw;
            }
        }
        RefreshStatus("Install phase finished. Review per-mod results below.");
    }

    private async Task RunAsync(Func<CancellationToken, Task> action)
    {
        if (running is not null) return;
        using var source = new CancellationTokenSource();
        running = source;
        RefreshStatus();
        try { await action(source.Token); }
        catch (Exception error) when (IsBatchError(error)) { RefreshStatus(Explain(error, source.Token)); }
        finally
        {
            running = null;
            RefreshStatus();
        }
    }

    private void RefreshStatus(string? message = null)
    {
        guidance = message ?? guidance;
        status.Text = $"{items.Count(item => item.Download == "Downloaded")} downloaded · "
                + $"{items.Count(item => item.Install == "Installed")} installed · "
                + $"{items.Count(item => item.Install == "Already installed")} already installed · "
                + $"{items.Count(item => item.Download == "Not confirmed" || item.Install == "Not confirmed")} unconfirmed\n{guidance}";
        for (var i = 0; i < items.Length; i++)
        {
            var entry = items[i];
            var cells = results.Rows[i].Cells;
            cells[3].Value = entry.Download;
            cells[4].Value = entry.Install;
            cells[5].Value = entry.Archive is null ? "" : Path.GetFileName(entry.Archive.Path);
            cells[6].Value = entry.Detail;
        }
        download.Enabled = running is null && items.Any(item => item.Download == "Not started");
        install.Text = $"Install downloaded batch ({items.Count(IsReady)})";
        install.Enabled = running is null && items.Any(IsReady);
        stop.Enabled = running is not null;
    }

    private static bool IsBatchError(Exception error) =>
        error is IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception or
            COMException or ElementNotAvailableException or ElementNotEnabledException or OperationCanceledException;

    private static string Explain(Exception error, CancellationToken token) => error is OperationCanceledException
        ? token.IsCancellationRequested
            ? "Stopped. A download or install already started may continue outside the companion."
            : "Timed out waiting for confirmation. Check your browser or Vortex before continuing."
        : error.Message;
}
