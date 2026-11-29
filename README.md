# Vortex Companion

A Windows 11 companion for updating Cyberpunk 2077 mods through Vortex and Nexus Mods. It uses Windows UI Automation to identify controls rather than clicking screen coordinates.

## Run

Install the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) on Windows, then run this command from the repository folder:

```powershell
dotnet run --project VortexCompanion.csproj
```

### Choose a workflow

| I want to… | Start here |
| --- | --- |
| Submit updates without waiting for each installation | **Vortex auto-clicker… → Scan Mods table** |
| Download archives first, then install the batch later | **View mod report… → Download first, install later…** |
| Wait for each replacement to be verified before starting the next | **View mod report… → Queue eligible updates…** |
| Inspect installed versions without changing anything | **View mod report…** |

The supported UI is **English Vortex 2.11.0**. For live automation, keep **Cyberpunk 2077 → Mods** open. Browser prompts, installer choices, and replacement decisions remain yours. This project is not affiliated with Nexus Mods.

## Vortex auto-clicker (no backup)

Open **Cyberpunk 2077 → Mods** in Vortex, check for updates, and expand **Update available** if the table is grouped. Open **Vortex auto-clicker…**, click **Scan Mods table**, then use Ctrl/Shift or **Select all listed** and click **Start selected updates** once. The scan scrolls through the table automatically and restores its original scroll position. The clicker invokes the individual update buttons and uses **Slow download** on the matching Nexus pages. It waits for each browser-to-Vortex handoff, not for each installation, before starting the next update. Results show which requests were submitted, not whether Vortex installed them. Click **Stop** or hold Ctrl+Alt to stop further clicks, not work already handed to Vortex.

This mode lets Vortex download and install as it normally would. To keep all installs until a separate action, use **Download first, install later** instead.

This mode respects Vortex's filters and collapsed groups and only lists rows whose identity and version it can read from the English UI. Handle browser handoff and Vortex prompts yourself; the clicker does not click a generic **Replace**, change all profiles, or guess an installer choice.

## Filter by mod name

1. In Vortex, open **Cyberpunk 2077 → Mods** and make sure the **Mod Name** column is visible.
2. In the companion, enter a mod name (the default is `RED4ext`) and choose **Preview**. The preview shows the current and proposed filter.
3. Choose **Apply filter**. To clear it, empty the companion's text box, preview again, and apply.

## Check for updates

Keep **Cyberpunk 2077 → Mods** open and make sure **Check for Updates** is visible on the Vortex toolbar. In the companion, choose **Check for updates…** to preview the action, then select **OK** to request the check or **Cancel** to leave Vortex alone. Vortex may contact Nexus Mods and refresh its cached update metadata. Follow progress and results in Vortex; a requested check does not mean the check completed or that updates are compatible with your game version.

The prototype targets the English Vortex 2.11.0 interface. It stops if it cannot identify the intended control or if the Vortex window changes between preview and confirmation. The companion never clicks **Update All** or **Deploy**.

## Read-only mod report

Choose **View mod report…** to read the newest automatic Vortex JSON backup (`hourly.json` or `startup.json` under `%APPDATA%\Vortex\temp\state_backups_full`). The report shows the backup time and lists installed Cyberpunk 2077 mod entries, including disabled mods but excluding collections and download-only entries. It does not open the live database, start a Nexus check, or inspect unmanaged mods.

To report on a check you just ran, wait for it to finish in Vortex, then use Vortex's **Settings → Workarounds → Create Backup**. In the companion, choose **Open backup file…** and select that JSON. The automatic backup does not necessarily include the most recent check.

**Candidate** means Vortex's cache identifies a different file ID, not that the update is live or safe to install. **Manual review** means the cache can't identify the replacement file or reports a version difference without matching file IDs. **None indicated** is not a live “up to date” result. Vortex's stored check time is shown where available.

Compatibility describes the *installed* release, not an update candidate. The game patch comes from the discovered game executable. **Confirmed** is limited to exact releases with checked author documentation; the report shows the source URL. Everything else is **Unknown**. Neither label verifies dependencies or how your full mod setup behaves in-game.

## Update mods one by one

1. Select rows marked **Yes** in **Can queue?** (Ctrl or Shift for multiple rows), then choose **Queue eligible updates…**. If your selection includes rows that cannot be queued, the companion shows how many it will leave out before opening the queue. Use a fresh backup after checking for updates if the live versions no longer match the report.
2. Review your selections, then choose **Start queue** once. The companion handles them in order. It locates the exact live row, using the Mod Name filter if needed, and rechecks both versions before invoking Vortex's individual update. Clear the filter in Vortex to restore the full list.
3. If the exact Nexus file page opens in Brave, Chrome, Edge, or Firefox and exposes **Slow download**, the companion clicks it once. Nexus still controls the countdown and rate. Let the browser hand the file to Vortex for its normal installation flow. Handle login, open-Vortex, collection, installer, and replacement prompts yourself.
4. The companion waits for Vortex to show the requested version on the original row (or for a newer automatic backup to confirm the exact installed Nexus file on that row) before starting the next mod. It pauses if it cannot confirm the replacement within 20 minutes; it will not guess from the filename or install a second copy. Use **Resume queue** to recheck without requesting a second download, or **Skip this mod** if you have reviewed a separate variant in Vortex. If the archive only downloaded locally, stop the queue and use **Install from file in Vortex…**, then resume. **Stop after current action** stops further automation, not downloads or installs already underway.

This uses normal individual updates, not premium bulk downloading. The report's compatibility column covers the installed version only; review each proposed release before installing.

## Download first, install later

1. Set your browser to save downloads directly to a dedicated empty folder. Do not use that folder for other downloads during the batch.
2. Select eligible mods in the report, then choose **Download first, install later… → Download selected updates…** and pick that same folder. The companion opens each selected file's **manual** Nexus download page and clicks **Slow download** when it can identify it. It stages archives without asking Vortex to install them. Downloads are still matched one at a time; Nexus controls the delay and speed.
3. Review the rows and compatibility, then click **Install downloaded batch** once. Keep Vortex on Cyberpunk 2077 → Mods. The companion submits only the archives it staged in this window, one at a time, and waits for a Vortex install result before submitting the next. Answer any Vortex installer or replacement prompts yourself.

The table shows each mod's version change, Nexus file ID, download status, archive name, Vortex install status, and details. A successful install does not verify which version is active, that deployment completed, or that the game runs. The batch stops on uncertainty instead of using an unrelated archive or assuming an install succeeded. Batch results are kept in the open window, not saved across restarts.

## Find mods and keep results

In the report, search by mod name or turn on **Queueable only**. **Select shown candidates** selects only eligible rows matching those filters. Hidden rows cannot enter a queue. **Save shown rows…** exports the currently visible report to CSV, not the full inventory.

Use **Save results…** in the auto-clicker or download-first batch to keep outcomes before closing the window. The verified queue shows its progress and keeps a history of installed, already installed, and skipped entries.

## Developer checks

Run these on Windows with the .NET 8 SDK and PowerShell 7. The smoke checks use a synthetic inventory; they do not click Vortex, access Nexus, or install anything.

```powershell
dotnet build VortexCompanion.csproj --configuration Release --warnaserror
pwsh -NoProfile -STA -File ./Test-Companion.ps1
```
