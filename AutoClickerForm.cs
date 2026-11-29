using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace VortexCompanion;

internal sealed class AutoClickerForm : CompanionWindow
{
    private readonly System.Windows.Forms.Timer stopKeys = new() { Interval = 30 };
    private readonly ListBox updates = new()
    {
        Dock = DockStyle.Fill, AccessibleName = "Vortex updates", SelectionMode = SelectionMode.MultiExtended,
    };
    private readonly ListBox results = new() { Dock = DockStyle.Fill, AccessibleName = "Update results", HorizontalScrollbar = true };
    private readonly Button refresh = new() { Text = "Scan Mods table", AutoSize = true };
    private readonly Button selectAll = new() { Text = "Select all listed", AutoSize = true };
    private readonly Button start = new() { AutoSize = true };
    private readonly Button stop = new() { Text = "Stop", AutoSize = true };
    private readonly Button export = new() { Text = "Save results…", AutoSize = true };
    private readonly Label status = new() { AutoSize = true, MaximumSize = new(600, 0) };
    private VortexWindow window;
    private CancellationTokenSource? running;

    private sealed record Choice(ModUpdateTarget Target)
    {
        public override string ToString() => $"{Target.Name}: {Target.Installed} → {Target.Candidate}";
    }

    public AutoClickerForm()
    {
        Text = "Vortex Auto-clicker";
        ClientSize = new(690, 460);
        MinimumSize = new(540, 290);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(10) };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 55));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 45));
        layout.Controls.Add(new Label
        {
            AutoSize = true,
            MaximumSize = new(600, 0),
            Text = "Open Cyberpunk 2077 → Mods. Expand Update available, scan the table, then start the selected updates together."
        }, 0, 0);
        layout.Controls.Add(Section("Available updates", updates), 0, 1);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
        actions.Controls.AddRange([refresh, selectAll, start, stop, export]);
        layout.Controls.Add(actions, 0, 2);
        layout.Controls.Add(status, 0, 3);
        layout.Controls.Add(Section("Results of the latest run", results), 0, 4);
        Controls.Add(layout);
        export.Click += (_, _) => ExportResults("vortex-update-results.csv",
            results.Items.Cast<string>().Select(result => new[] { result }).Prepend(["Update result"]));

        refresh.Click += async (_, _) => await RunAsync(async token =>
        {
            updates.Items.Clear();
            status.Text = "Scanning the Mods table from top to bottom…";
            var snapshot = await Task.Run(() => VortexMods.ScanClickableUpdates(token), token);
            window = snapshot.Window;
            foreach (var target in snapshot.Targets) updates.Items.Add(new Choice(target));
            status.Text = updates.Items.Count == 0
                ? "No supported updates found. Check for updates in Vortex, expand Update available, and make the Version column visible."
                : $"Found {updates.Items.Count} supported update(s) across the table. Use Ctrl/Shift or Select all listed.";
        });
        selectAll.Click += (_, _) =>
        {
            for (var i = 0; i < updates.Items.Count; i++) updates.SetSelected(i, true);
        };
        start.Click += async (_, _) =>
        {
            var selected = updates.SelectedItems.Cast<Choice>().ToArray();
            if (selected.Length == 0) return;
            await RunAsync(async token =>
            {
                results.Items.Clear();
                foreach (var choice in selected) results.Items.Add($"{choice} — Not started");
                for (var i = 0; i < selected.Length; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var choice = selected[i];
                    var target = choice.Target;
                    status.Text = $"Submitting {i + 1} of {selected.Length}: {target.Name}";
                    results.Items[i] = $"{choice} — Checking Vortex";
                    var dispatched = false;
                    try
                    {
                        var (current, installed) = await Task.Run(() => VortexMods.PreviewModUpdate(target), token);
                        if (current != window) throw new InvalidOperationException("The Vortex window changed. Scan the Mods table again.");
                        if (installed)
                        {
                            results.Items[i] = $"{choice} — Already installed";
                            updates.Items.Remove(choice);
                            continue;
                        }

                        var existing = await Task.Run(() => NexusDownload.ExistingDocuments(target.NexusModId), token);
                        var since = DateTimeOffset.UtcNow;
                        await Task.Run(() =>
                        {
                            token.ThrowIfCancellationRequested();
                            VortexMods.RequestModUpdate(window, target);
                        }, token);
                        dispatched = true;
                        var clicked = await Task.Run(() => NexusDownload.TryClickNewPage(target.NexusModId, existing, token), token);
                        results.Items[i] = clicked ? $"{choice} — Waiting for browser handoff" : $"{choice} — Waiting for Vortex";
                        if (!await WaitForHandoff(since, target, token))
                        {
                            results.Items[i] = $"{choice} — Handoff not confirmed";
                            status.Text = "Paused. Check Nexus or Vortex for a prompt. Remaining updates were not started.";
                            return;
                        }
                        results.Items[i] = $"{choice} — Sent to Vortex; installation not verified";
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        results.Items[i] = $"{choice} — Stopped; {(dispatched ? "request already sent" : "not submitted")}";
                        throw;
                    }
                    catch (Exception error) when (IsAutomationError(error))
                    {
                        results.Items[i] = $"{choice} — {error.Message}";
                        status.Text = "Paused. Remaining updates were not started.";
                        return;
                    }
                    finally
                    {
                        if (dispatched) updates.Items.Remove(choice);
                    }
                }
                status.Text = "All selected updates were submitted or already installed. Check Vortex for install progress and prompts.";
            });
        };
        stop.Click += (_, _) => running?.Cancel();
        stopKeys.Tick += (_, _) =>
        {
            // Poll only while running. A modifier-only chord is not a normal
            // RegisterHotKey binding, and we don't need to intercept keystrokes.
            if (IsKeyPressed(Keys.ControlKey) && IsKeyPressed(Keys.Menu)) running?.Cancel();
        };
        Disposed += (_, _) => stopKeys.Dispose();
        updates.SelectedIndexChanged += (_, _) => SetButtons();
        FormClosing += (_, args) =>
        {
            if (running is null) return;
            args.Cancel = true;
            running.Cancel();
        };
        status.Text = "Hold Ctrl+Alt to stop further clicks.";
        SetButtons();
    }

    private async Task RunAsync(Func<CancellationToken, Task> action)
    {
        if (running is not null) return;
        using var run = new CancellationTokenSource();
        running = run;
        stopKeys.Start();
        SetButtons();
        try { await action(run.Token); }
        catch (OperationCanceledException) when (run.IsCancellationRequested)
        {
            status.Text = "Stopped. Any download or install already handed to Vortex may continue.";
        }
        catch (Exception error) when (IsAutomationError(error))
        {
            status.Text = $"Paused: {error.Message}";
        }
        finally
        {
            stopKeys.Stop();
            running = null;
            SetButtons();
        }
    }

    private void SetButtons()
    {
        refresh.Enabled = updates.Enabled = running is null;
        selectAll.Enabled = running is null && updates.Items.Count > 0;
        start.Text = $"Start selected updates ({updates.SelectedItems.Count})";
        start.Enabled = running is null && updates.SelectedItems.Count > 0;
        stop.Enabled = running is not null;
        export.Enabled = running is null && results.Items.Count > 0;
    }

    private async Task<bool> WaitForHandoff(DateTimeOffset since, ModUpdateTarget target, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            while (!await Task.Run(() => VortexHandoff.Received(since, target.NexusModId) ||
                VortexMods.IsUpdateInstalled(window, target), timeout.Token))
                await Task.Delay(500, timeout.Token);
            return true;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return false; }
    }

    private static bool IsAutomationError(Exception error) => error is InvalidOperationException or COMException or
        ElementNotAvailableException or ElementNotEnabledException or System.IO.IOException or UnauthorizedAccessException;

    private static bool IsKeyPressed(Keys key) => (GetAsyncKeyState((int)key) & 0x8000) != 0;

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);
}
