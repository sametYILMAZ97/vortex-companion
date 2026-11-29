# Run on Windows after a Release build. Uses a temporary synthetic backup, never the user's Vortex installation.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
$dll = Join-Path $PSScriptRoot 'bin\Release\net8.0-windows\VortexCompanion.dll'
$app = [Reflection.Assembly]::LoadFrom($dll)
function Controls($parent) {
    foreach ($child in $parent.Controls) { $child; Controls $child }
}
function Check($condition, $message) { if (!$condition) { throw $message } }

$backup = [IO.Path]::GetTempFileName()
$reportWindow = $null
$queueWindow = $null
try {
    $mods = @{
        alpha = @{ state = 'installed'; attributes = @{ name = 'Alpha'; source = 'nexus'; modId = 1; version = '1'; newestVersion = '2'; fileId = 10; newestFileId = 11 } }
        beta = @{ state = 'installed'; attributes = @{ name = 'Beta'; source = 'nexus'; modId = 2; version = '1'; fileId = 20; newestFileId = 20 } }
        gamma = @{ state = 'installed'; attributes = @{ name = '=Gamma,"quoted"'; version = '1' } }
    }
    @{ persistent = @{ mods = @{ cyberpunk2077 = $mods } } } | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $backup -Encoding utf8
    $report = $app.GetType('VortexCompanion.ModReport').GetMethod('Read').Invoke($null, [object[]]@([string]$backup))
    $reportWindow = [Activator]::CreateInstance($app.GetType('VortexCompanion.ModReportForm'), [object[]]@($report))
    $reportWindow.Show()
    $controls = @(Controls $reportWindow)
    $search = $controls | Where-Object AccessibleName -eq 'Search by mod name'
    $grid = $controls | Where-Object AccessibleName -eq 'Installed mods report'
    $eligible = $controls | Where-Object Text -eq 'Queueable only'
    $select = $controls | Where-Object Text -eq 'Select shown candidates'
    $batch = $controls | Where-Object Text -eq 'Download first, install later…'
    $eligible.Checked = $true
    $select.PerformClick()
    Check ($grid.SelectedRows.Count -eq 1 -and $batch.Enabled) 'Eligible-only select all failed'
    $search.Text = 'Beta'
    Check ($grid.Rows.GetRowCount([Windows.Forms.DataGridViewElementStates]::Visible) -eq 0 -and !$batch.Enabled) 'Hidden selection still actionable'
    $eligible.Checked = $false
    Check ($grid.Rows.GetRowCount([Windows.Forms.DataGridViewElementStates]::Visible) -eq 1) 'Name search failed'
    $search.Text = '=gamma'
    $flags = [Reflection.BindingFlags]'NonPublic,Static'
    $ui = $app.GetType('VortexCompanion.CompanionWindow')
    $rows = $ui.GetMethod('GridRows', $flags).Invoke($null, [object[]]@($grid.PSObject.BaseObject))
    $writer = [IO.StringWriter]::new()
    $null = $ui.GetMethod('WriteCsv', $flags).Invoke($null, [object[]]@($writer, $rows))
    $export = $writer.ToString() | ConvertFrom-Csv
    Check (@($export).Count -eq 1 -and $export.Mod -eq "'=Gamma,`"quoted`"") 'Filtered CSV export, quoting or spreadsheet protection failed'

    $target = ($report.Mods | Where-Object Name -eq Alpha).Target
    $queue = [Array]::CreateInstance($target.GetType(), 1)
    $queue.SetValue($target, 0)
    $queueWindow = [Activator]::CreateInstance($app.GetType('VortexCompanion.ModUpdateForm'), [object[]]@(,$queue))
    $queueWindow.Show()
    $controls = @(Controls $queueWindow)
    ($controls | Where-Object Text -eq 'Skip this mod').PerformClick()
    Check (($controls | Where-Object AccessibleName -eq 'Queue progress').Value -eq 1) 'Queue progress did not advance'
    Check (($controls | Where-Object AccessibleName -eq 'Queue history').Items[0] -like 'Skipped*Alpha*') 'Queue history did not retain the outcome'
    'Passed: report search, eligibility, hidden-selection guard, filtered CSV export, queue progress and history.'
}
finally {
    if ($queueWindow) { $queueWindow.Dispose() }
    if ($reportWindow) { $reportWindow.Dispose() }
    [IO.File]::Delete($backup)
}
