using System.IO;
using System.Text;

namespace VortexCompanion;

// Shared window chrome keeps keyboard focus, colors, and scaling native to Windows.
internal class CompanionWindow : Form
{
    protected CompanionWindow()
    {
        AutoScaleMode = AutoScaleMode.Font;
        StartPosition = FormStartPosition.CenterParent;
        ShowIcon = false;
    }

    protected static GroupBox Section(string title, Control content)
    {
        var group = new GroupBox { Text = title, Dock = DockStyle.Fill, Padding = new Padding(8) };
        content.Dock = DockStyle.Fill;
        group.Controls.Add(content);
        return group;
    }

    protected void ExportResults(string filename, IEnumerable<IEnumerable<string?>> rows)
    {
        using var dialog = new SaveFileDialog
        {
            Title = "Save results as CSV", Filter = "CSV file (*.csv)|*.csv",
            FileName = filename, DefaultExt = "csv", OverwritePrompt = true,
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            using var output = new StreamWriter(dialog.FileName, false, new UTF8Encoding(true));
            WriteCsv(output, rows);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, error.Message, "Could not save results", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    internal static void WriteCsv(TextWriter output, IEnumerable<IEnumerable<string?>> rows)
    {
        foreach (var row in rows) output.WriteLine(string.Join(",", row.Select(Escape)));
        static string Escape(string? input)
        {
            var text = input ?? "";
            if (text.TrimStart() is [('=' or '+' or '-' or '@'), ..] || text.StartsWith('\t') || text.StartsWith('\r'))
                text = "'" + text;
            return "\"" + text.Replace("\"", "\"\"") + "\"";
        }
    }

    protected static IEnumerable<IEnumerable<string?>> GridRows(DataGridView grid)
    {
        yield return grid.Columns.Cast<DataGridViewColumn>().Select(column => column.HeaderText);
        foreach (DataGridViewRow row in grid.Rows)
            if (row.Visible && !row.IsNewRow) yield return row.Cells.Cast<DataGridViewCell>().Select(cell => cell.Value?.ToString());
    }
}
