namespace VortexCompanion;

internal sealed class ModReportForm : CompanionWindow
{
    public ModReportForm(ModReport report)
    {
        Text = "Cyberpunk 2077 mod report";
        ClientSize = new(1040, 580);
        MinimumSize = new(640, 380);
        var grid = new DataGridView
        {
            Dock = DockStyle.Fill,
            ReadOnly = true,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            RowHeadersVisible = false,
            MultiSelect = true,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            ClipboardCopyMode = DataGridViewClipboardCopyMode.EnableAlwaysIncludeHeaderText,
            AccessibleName = "Installed mods report",
        };
        grid.Columns.AddRange(
            new DataGridViewTextBoxColumn { HeaderText = "Mod", Width = 260 },
            new DataGridViewTextBoxColumn { HeaderText = "Installed", Width = 90 },
            new DataGridViewTextBoxColumn { HeaderText = "Can queue?", Width = 90 },
            new DataGridViewTextBoxColumn { HeaderText = "Cached update", Width = 115 },
            new DataGridViewTextBoxColumn { HeaderText = "Candidate", Width = 105 },
            new DataGridViewTextBoxColumn { HeaderText = "Vortex checked (UTC)", Width = 140 },
            new DataGridViewTextBoxColumn { HeaderText = "Installed compatibility", Width = 145 },
            new DataGridViewTextBoxColumn { HeaderText = "Compatibility source", Width = 320 });
        foreach (var row in report.Mods)
        {
            var index = grid.Rows.Add(row.Name, row.Installed, row.Target is null ? "No" : "Yes", row.Update switch
            {
                CachedUpdate.Candidate => "Candidate",
                CachedUpdate.ManualReview => "Manual review",
                CachedUpdate.NotIndicated => "None indicated",
                _ => "Unknown",
            }, row.Candidate, row.CheckedAt?.UtcDateTime.ToString("u")[..16] ?? "—", row.Compatibility, row.Evidence);
            grid.Rows[index].Tag = row.Target;
        }
        grid.ClearSelection();
        var summary = new Label
        {
            AutoSize = true,
            Padding = new Padding(8),
            Text = $"Vortex backup: {report.BackupName} ({report.BackupTimeUtc:u}) — not live\n"
                + $"Game patch: {report.Patch} (file version: {report.Build}) | Installed mods: {report.Mods.Count} | Collections excluded: {report.Collections}\n"
                + $"Cached candidates: {Count(CachedUpdate.Candidate)} | Manual review: {Count(CachedUpdate.ManualReview)} | "
                + $"None indicated: {Count(CachedUpdate.NotIndicated)} | Unknown: {Count(CachedUpdate.Unknown)}\n"
                + "Cache only. Confirmed means documented patch support for the installed release, not verified dependencies or in-game behavior.",
        };
        var search = new TextBox { Width = 210, PlaceholderText = "Search by mod name", AccessibleName = "Search by mod name" };
        var eligibleOnly = new CheckBox { Text = "Queueable only", AutoSize = true };
        var selectShown = new Button { Text = "Select shown candidates", AutoSize = true };
        var export = new Button { Text = "Save shown rows…", AutoSize = true };
        var matches = new Label { AutoSize = true, Margin = new Padding(6) };
        var filters = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Padding = new Padding(4) };
        filters.Controls.AddRange([search, eligibleOnly, selectShown, export, matches]);
        selectShown.Click += (_, _) =>
        {
            grid.ClearSelection();
            foreach (DataGridViewRow row in grid.Rows)
                if (row.Visible && row.Tag is ModUpdateTarget) row.Selected = true;
        };
        export.Click += (_, _) => ExportResults("cyberpunk-mod-report.csv", GridRows(grid));

        var selected = new Button { AutoSize = true };
        var batch = new Button { Text = "Download first, install later…", AutoSize = true };
        var selectionStatus = new Label { AutoSize = true, Margin = new Padding(8, 8, 0, 0) };
        search.TextChanged += (_, _) => FilterRows();
        eligibleOnly.CheckedChanged += (_, _) => FilterRows();
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Padding = new Padding(4) };
        actions.Controls.Add(selected);
        actions.Controls.Add(batch);
        actions.Controls.Add(selectionStatus);
        grid.SelectionChanged += (_, _) => ShowSelection();
        selected.Click += (_, _) => OpenSelected(batchMode: false);
        batch.Click += (_, _) => OpenSelected(batchMode: true);
        void OpenSelected(bool batchMode)
        {
            var targets = SelectedTargets();
            if (targets.Length == 0) return;
            var excluded = grid.SelectedRows.Count - targets.Length;
            if (excluded > 0 && MessageBox.Show(this,
                    $"Queue {targets.Length} eligible update(s) and leave {excluded} other selected row(s) out?\n\n"
                    + "No update starts until you confirm it in the queue.",
                    "Review mixed selection", MessageBoxButtons.OKCancel, MessageBoxIcon.Information,
                    MessageBoxDefaultButton.Button2) != DialogResult.OK) return;

            using Form queue = batchMode ? new DownloadBatchForm(targets) : new ModUpdateForm(targets);
            queue.ShowDialog(this);
        }
        ShowSelection();
        var layout = new TableLayoutPanel { ColumnCount = 1, RowCount = 4, Dock = DockStyle.Fill, Padding = new Padding(6) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(summary, 0, 0);
        layout.Controls.Add(filters, 0, 1);
        layout.Controls.Add(grid, 0, 2);
        layout.Controls.Add(actions, 0, 3);
        Controls.Add(layout);
        Shown += (_, _) => { FilterRows(); search.Focus(); };

        void FilterRows()
        {
            var term = search.Text.Trim();
            int visible = 0, queueable = 0;
            grid.CurrentCell = null;
            foreach (DataGridViewRow row in grid.Rows)
            {
                var show = (!eligibleOnly.Checked || row.Tag is ModUpdateTarget) &&
                    (row.Cells[0].Value?.ToString() ?? "").Contains(term, StringComparison.OrdinalIgnoreCase);
                if (!show) row.Selected = false;
                row.Visible = show;
                if (!show) continue;
                visible++;
                if (row.Tag is ModUpdateTarget) queueable++;
            }
            matches.Text = $"{visible} of {grid.Rows.Count} shown";
            selectShown.Enabled = queueable > 0;
            export.Enabled = visible > 0;
            ShowSelection();
        }

        int Count(CachedUpdate state) => report.Mods.Count(mod => mod.Update == state);

        ModUpdateTarget[] SelectedTargets() => grid.SelectedRows.Cast<DataGridViewRow>().Where(row => row.Visible)
            .OrderBy(row => row.Index).Select(row => row.Tag).OfType<ModUpdateTarget>().ToArray();

        void ShowSelection()
        {
            var eligible = SelectedTargets().Length;
            var excluded = grid.SelectedRows.Count - eligible;
            selected.Text = $"Queue eligible updates ({eligible})…";
            selected.Enabled = eligible > 0;
            batch.Enabled = eligible > 0;
            selectionStatus.Text = excluded > 0
                ? $"{excluded} selected row(s) cannot be queued."
                : "Use Ctrl or Shift to select rows marked Yes.";
        }
    }
}
