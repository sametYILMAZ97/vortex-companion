using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace VortexCompanion;

internal sealed class ModUpdateForm : CompanionWindow
{
    private readonly IReadOnlyList<ModUpdateTarget> queue;
    private readonly Label item = new() { AutoSize = true, MaximumSize = new(710, 0) };
    private readonly Label status = new() { AutoSize = true, MaximumSize = new(710, 0) };
    private readonly Button start = new() { AutoSize = true };
    private readonly Button stop = new() { Text = "Stop after current action", AutoSize = true };
    private readonly Button install = new() { Text = "Install from file in Vortex…", AutoSize = true };
    private readonly Button skip = new() { Text = "Skip this mod", AutoSize = true };
    private readonly ListBox history = new() { AccessibleName = "Queue history", HorizontalScrollbar = true };
    private readonly ProgressBar progress = new() { Dock = DockStyle.Top, AccessibleName = "Queue progress" };
    private int index;
    private VortexWindow? requestedWindow;
    private DateTime requestedUtc;
    private CancellationTokenSource? running;
    private bool openingPicker;

    public ModUpdateForm(IReadOnlyList<ModUpdateTarget> queue)
    {
        this.queue = queue;
        Text = "One-by-one mod updates";
        ClientSize = new(750, 300);
        MinimumSize = new(720, 300);
        var layout = new TableLayoutPanel { ColumnCount = 1, Dock = DockStyle.Fill, Padding = new Padding(12) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (var row = 0; row < 4; row++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        progress.Maximum = Math.Max(1, queue.Count);
        layout.Controls.Add(item);
        layout.Controls.Add(progress);
        var actions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        actions.Controls.AddRange([start, stop, install, skip]);
        layout.Controls.Add(actions);
        layout.Controls.Add(status);
        layout.Controls.Add(Section("Completed and skipped items", history));
        Controls.Add(layout);

        start.Click += async (_, _) => await RunQueueAsync();
        stop.Click += (_, _) =>
        {
            running?.Cancel();
            stop.Enabled = false;
            status.Text = "Stopping automation. Downloads or installs already handed to Vortex are not canceled.";
        };
        skip.Click += (_, _) =>
        {
            if (running is not null || openingPicker) return;
            Advance("Skipped");
            status.Text = "Skipped. Start the remaining queue when ready.";
        };
        install.Click += async (_, _) =>
        {
            if (running is not null || openingPicker || requestedWindow is not { } window) return;
            openingPicker = true;
            SetButtons();
            try
            {
                await Task.Run(() => VortexMods.OpenInstallFromFile(window));
                status.Text = "Choose the correct archive in Vortex. Then use Resume queue to verify the result.";
            }
            catch (Exception error) when (IsAutomationError(error))
            {
                status.Text = error.Message;
            }
            finally
            {
                openingPicker = false;
                SetButtons();
            }
        };
        FormClosing += (_, args) =>
        {
            if (running is null) return;
            running.Cancel();
            args.Cancel = true;
        };
        status.Text = "Start queue approves the listed updates in order. Review compatibility first. "
            + "Nexus and Vortex prompts still need your input. The queue only advances after Vortex shows the requested version.";
        ShowPosition();
    }

    private async Task RunQueueAsync()
    {
        if (running is not null || openingPicker || index >= queue.Count) return;
        using var run = new CancellationTokenSource();
        running = run;
        SetButtons();
        try
        {
            while (index < queue.Count)
            {
                run.Token.ThrowIfCancellationRequested();
                var target = queue[index];
                if (requestedWindow is null)
                {
                    status.Text = $"Locating {target.Name} in Vortex…";
                    var (window, alreadyInstalled) = await Task.Run(() => VortexMods.PreviewModUpdate(target));
                    run.Token.ThrowIfCancellationRequested();
                    if (alreadyInstalled)
                    {
                        Advance("Already installed");
                        continue;
                    }
                    requestedUtc = DateTime.UtcNow;
                    await Task.Run(() => VortexMods.RequestModUpdate(window, target), run.Token);
                    requestedWindow = window;
                    status.Text = "Looking for the matching Nexus Slow download button…";
                    var clicked = await Task.Run(() => NexusDownload.TryStartFreeDownload(target, run.Token));
                    status.Text = clicked
                        ? "Slow download started. Waiting for Vortex to show the installed version."
                        : "Update requested. If Nexus or Vortex is showing a prompt, finish it there.";
                }
                else
                {
                    status.Text = "Checking Vortex for the installed version. No second download was requested.";
                }

                var approved = requestedWindow.Value;
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(run.Token);
                wait.CancelAfter(TimeSpan.FromMinutes(20));
                try
                {
                    while (!await Task.Run(() => ModReport.BackupConfirmsInstall(target, requestedUtc) ||
                        VortexMods.CheckInstallProgress(approved, target), wait.Token))
                        await Task.Delay(TimeSpan.FromSeconds(2), wait.Token);
                }
                catch (OperationCanceledException) when (!run.IsCancellationRequested)
                {
                    status.Text = $"Paused: Vortex did not show {target.Candidate} on the original mod row. "
                        + "Finish any browser or installer prompts, then resume. If Vortex installed a separate row, verify it there and skip this item.";
                    return;
                }
                run.Token.ThrowIfCancellationRequested();
                Advance("Verified installed");
            }

            status.Text = "Queue finished. Review deployment and game compatibility in Vortex.";
        }
        catch (OperationCanceledException) when (run.IsCancellationRequested)
        {
            status.Text = "Queue stopped. Already dispatched downloads or installs may continue in Vortex.";
        }
        catch (Exception error) when (IsAutomationError(error))
        {
            status.Text = $"Queue paused: {error.Message}";
        }
        finally
        {
            running = null;
            SetButtons();
        }
    }

    private void Advance(string outcome)
    {
        var target = queue[index];
        history.Items.Add($"{outcome} — {target.Name}: {target.Installed} → {target.Candidate}");
        history.TopIndex = history.Items.Count - 1;
        index++;
        progress.Value = index;
        requestedWindow = null;
        ShowPosition();
    }

    private void ShowPosition()
    {
        item.Text = index < queue.Count
            ? $"{index + 1} of {queue.Count}: {queue[index].Name}\n{queue[index].Installed} → {queue[index].Candidate}"
            : "Reached the end of the selected updates.";
        SetButtons();
    }

    private void SetButtons()
    {
        start.Text = index == 0 && requestedWindow is null ? "Start queue" : "Resume queue";
        var idle = running is null && !openingPicker;
        start.Enabled = idle && index < queue.Count;
        stop.Enabled = running is not null && !running.IsCancellationRequested;
        install.Enabled = idle && requestedWindow is not null;
        skip.Enabled = idle && index < queue.Count;
    }

    private static bool IsAutomationError(Exception error) =>
        error is InvalidOperationException or COMException or ElementNotAvailableException or ElementNotEnabledException or IOException;
}
