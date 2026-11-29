using System.IO;
using System.Runtime.InteropServices;

namespace VortexCompanion;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new CompanionForm());
    }
}

internal sealed class CompanionForm : CompanionWindow
{
    private readonly TextBox filter = new() { Text = "RED4ext", AccessibleName = "Mod name filter", Dock = DockStyle.Fill };
    private readonly Button preview = new() { Text = "Preview", AutoSize = true };
    private readonly Button apply = new() { Text = "Apply filter", AutoSize = true, Enabled = false };
    private readonly Button checkUpdates = new() { Text = "Check for updates…", AutoSize = true };
    private readonly Button clicker = new() { Text = "Vortex auto-clicker…", AutoSize = true };
    private readonly Button modReport = new() { Text = "View mod report…", AutoSize = true };
    private readonly Button openBackup = new() { Text = "Open backup file…", AutoSize = true };
    private readonly Label status = new() { Dock = DockStyle.Fill, AutoSize = true };
    private FilterPlan? plan;

    public CompanionForm()
    {
        Text = "Vortex Companion";
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new(640, 390);
        MinimumSize = new(480, 390);

        var layout = new TableLayoutPanel { ColumnCount = 1, Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(16) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        void AddWorkflow(string title, string description, params Button[] actions)
        {
            var panel = new TableLayoutPanel { AutoSize = true, ColumnCount = 1 };
            panel.Controls.Add(new Label { Text = description, AutoSize = true, Dock = DockStyle.Fill });
            var row = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Margin = Padding.Empty };
            row.Controls.AddRange(actions);
            panel.Controls.Add(row);
            var section = Section(title, panel);
            section.AutoSize = true;
            layout.Controls.Add(section);
        }
        AddWorkflow("Live updates", "Scan the Mods tab and submit updates directly to Vortex.", clicker, checkUpdates);
        AddWorkflow("Reports and batch installs", "Review a backup, choose candidates, or download archives to install later.", modReport, openBackup);
        layout.Controls.Add(new Label { Text = "Mod Name filter", AutoSize = true, Margin = new Padding(3, 10, 3, 2) });
        layout.Controls.Add(filter);
        var filterActions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
        filterActions.Controls.AddRange([preview, apply]);
        layout.Controls.Add(filterActions);
        layout.Controls.Add(status);
        Controls.Add(layout);
        status.Text = "Open Cyberpunk 2077 → Mods for live actions. Reports work with Vortex closed.";

        filter.TextChanged += (_, _) =>
        {
            InvalidatePlan();
            status.Text = "Filter text changed. Preview again before applying.";
        };
        preview.Click += async (_, _) => await RunAsync(async () =>
        {
            var requested = filter.Text;
            plan = await Task.Run(() => VortexMods.Preview(requested));
            status.Text = $"Vortex Mod Name: {Display(plan.Before)} → {Display(plan.After)}.\n"
                + "Apply changes only the filter. It does not select or modify any mods.";
        });
        apply.Click += async (_, _) =>
        {
            if (plan is not { } approved) return;
            await RunAsync(async () =>
            {
                await Task.Run(() => VortexMods.Apply(approved));
                status.Text = $"Vortex Mod Name is now {Display(approved.After)}.";
            });
        };
        checkUpdates.Click += async (_, _) => await RunAsync(async () =>
        {
            var window = await Task.Run(VortexMods.PreviewUpdateCheck);
            var approval = MessageBox.Show(
                this,
                "Run Check for Updates on the Cyberpunk 2077 Mods tab?\n\n"
                + "Vortex may contact Nexus Mods and refresh its update information. "
                + "The companion will not click Update All or download, install, or deploy any mods.",
                "Preview: Check for updates",
                MessageBoxButtons.OKCancel,
                MessageBoxIcon.Information,
                MessageBoxDefaultButton.Button2);
            if (approval != DialogResult.OK)
            {
                status.Text = "Update check canceled. Nothing was sent to Vortex.";
                return;
            }

            await Task.Run(() => VortexMods.RequestUpdateCheck(window));
            status.Text = "Update check requested. See Vortex for progress and results.";
        });
        modReport.Click += async (_, _) => await ShowReportAsync();
        clicker.Click += (_, _) =>
        {
            using var dialog = new AutoClickerForm();
            dialog.ShowDialog(this);
        };
        openBackup.Click += async (_, _) =>
        {
            using var picker = new OpenFileDialog { Title = "Open a Vortex state backup", Filter = "JSON backups (*.json)|*.json" };
            if (picker.ShowDialog(this) == DialogResult.OK) await ShowReportAsync(picker.FileName);
        };
    }

    private Task ShowReportAsync(string? backup = null) =>
        RunAsync(async () =>
        {
            try
            {
                var report = await Task.Run(() => ModReport.Read(backup));
                using var dialog = new ModReportForm(report);
                dialog.ShowDialog(this);
                status.Text = "Report read from a Vortex backup. The live database was not opened.";
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or
                System.Text.Json.JsonException or ArgumentException or OverflowException)
            {
                status.Text = $"Could not read the mod report: {error.Message}\n"
                    + "You can create a new backup in Vortex and open that file here.";
            }
        });
    private static string Display(string value) => value.Length == 0 ? "(empty)" : $"“{value}”";

    private void InvalidatePlan()
    {
        plan = null;
        apply.Enabled = false;
    }

    private async Task RunAsync(Func<Task> operation)
    {
        InvalidatePlan();
        preview.Enabled = filter.Enabled = checkUpdates.Enabled = modReport.Enabled = openBackup.Enabled = clicker.Enabled = false;
        status.Text = "Reading Vortex…";
        try
        {
            await operation();
        }
        catch (Exception error) when (error is InvalidOperationException or COMException or System.Windows.Automation.ElementNotAvailableException)
        {
            status.Text = $"{error.Message}\nCheck Vortex and preview again.";
        }
        finally
        {
            preview.Enabled = filter.Enabled = checkUpdates.Enabled = modReport.Enabled = openBackup.Enabled = clicker.Enabled = true;
            apply.Enabled = plan is not null;
        }
    }
}
