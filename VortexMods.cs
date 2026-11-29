using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Automation;

namespace VortexCompanion;

internal readonly record struct VortexWindow(int ProcessId, IntPtr Handle);
internal sealed record FilterPlan(VortexWindow Window, string Before, string After);

internal static class VortexMods
{
    public static FilterPlan Preview(string requested)
    {
        var (window, value) = FindFilter();
        return new(window, value.Current.Value, requested);
    }

    public static void Apply(FilterPlan plan)
    {
        var (window, value) = FindFilter();
        RequireSameWindow(plan.Window, window);
        if (value.Current.Value != plan.Before)
        {
            throw new InvalidOperationException("The Vortex filter changed after the preview.");
        }

        if (plan.Before == plan.After) return;
        SetFilter(value, plan.After);
    }

    private static void SetFilter(ValuePattern value, string text)
    {
        value.SetValue(text);
        if (!SpinWait.SpinUntil(() => value.Current.Value == text, TimeSpan.FromSeconds(2)))
        {
            throw new InvalidOperationException("Vortex did not confirm the new filter value.");
        }
    }

    public static VortexWindow PreviewUpdateCheck() => FindUpdateButton().Window;

    private const string UpdateLabel = "Mod can be updated (Current version: ";
    private const string UpdateId = "btn-version-";

    public static (VortexWindow Window, ModUpdateTarget[] Targets) ReadClickableUpdates()
    {
        var (window, root) = FindCyberpunkWindow();
        var buttons = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button);
        var found = new List<ModUpdateTarget>();
        foreach (AutomationElement button in root.FindAll(TreeScope.Descendants, buttons))
        {
            var current = button.Current;
            if (current.IsOffscreen || !current.IsEnabled ||
                !current.AutomationId.StartsWith(UpdateId, StringComparison.Ordinal) ||
                !current.Name.StartsWith(UpdateLabel, StringComparison.Ordinal) || !current.Name.EndsWith(')') ||
                !InVisibleModsPage(button)) continue;
            var row = FindAncestor(button, "xtr");
            var version = FindAncestor(button, "cell-version")?.Current.Name;
            if (row is null || version is null || !version.EndsWith(" " + current.Name, StringComparison.Ordinal) &&
                !version.Contains(" " + current.Name + " ", StringComparison.Ordinal)) continue;
            var installed = version[..version.IndexOf(" " + current.Name, StringComparison.Ordinal)];
            if (installed.EndsWith(" (default)", StringComparison.Ordinal))
                installed = installed[..^" (default)".Length];
            // Leave named variants to the user; the default dropdown can be
            // targeted by its own instance-specific update button.
            if (installed.Length == 0 || installed.Contains('(')) continue;
            var instance = current.AutomationId[UpdateId.Length..];
            var name = RowCellText(row, "cell-name");
            var candidate = current.Name[UpdateLabel.Length..^1];
            if (name is not null && candidate.Length > 0 && TryReadNexusModId(instance, out var modId))
                found.Add(new(instance, name, installed, candidate, modId, 0));
        }
        return (window, found.GroupBy(target => target.InstanceId).Where(group => group.Count() == 1)
            .Select(group => group.Single()).ToArray());
    }

    public static (VortexWindow Window, ModUpdateTarget[] Targets) ScanClickableUpdates(CancellationToken token)
    {
        var (window, root) = FindCyberpunkWindow();
        var inputs = NameFilterInputs(root);
        if (inputs.Length != 1)
            throw new InvalidOperationException("Open the Cyberpunk 2077 Mods table before scanning.");

        var scroll = FindTableScroll(inputs[0]);
        if (scroll is null) return ReadClickableUpdates();
        var startingPosition = scroll.Current.VerticalScrollPercent;
        var found = new Dictionary<string, ModUpdateTarget>(StringComparer.Ordinal);
        try
        {
            if (startingPosition > 0) MoveTo(0);
            for (var page = 0; page < 250; page++)
            {
                token.ThrowIfCancellationRequested();
                var snapshot = ReadClickableUpdates();
                RequireSameWindow(window, snapshot.Window);
                foreach (var target in snapshot.Targets) found.TryAdd(target.InstanceId, target);
                var position = scroll.Current.VerticalScrollPercent;
                if (position >= 99.95 || !scroll.Current.VerticallyScrollable)
                    return (window, found.Values.ToArray());

                // Convert the viewport's share of content to a share of the
                // scrollable distance, leaving overlap between consecutive scans.
                var view = scroll.Current.VerticalViewSize;
                var step = view > 0 && view < 100 ? 80 * view / (100 - view) : 2;
                MoveTo(Math.Min(100, position + Math.Clamp(step, 0.1, 80)));
                if (scroll.Current.VerticalScrollPercent <= position)
                    throw new InvalidOperationException("Vortex stopped scrolling before the end of the table.");
            }
            throw new InvalidOperationException("The Mods table did not reach its end within the scan limit. Narrow the Vortex filters and retry.");
        }
        finally
        {
            if (scroll.Current.VerticallyScrollable)
                scroll.SetScrollPercent(ScrollPattern.NoScroll, startingPosition);
        }

        void MoveTo(double position)
        {
            token.ThrowIfCancellationRequested();
            scroll.SetScrollPercent(ScrollPattern.NoScroll, position);
            if (token.WaitHandle.WaitOne(300)) token.ThrowIfCancellationRequested();
        }
    }

    private static ScrollPattern? FindTableScroll(AutomationElement filter)
    {
        var walker = TreeWalker.RawViewWalker;
        for (var parent = walker.GetParent(filter); parent is not null; parent = walker.GetParent(parent))
        {
            if (parent.Current.AutomationId == "page-Mods") break;
            if (parent.TryGetCurrentPattern(ScrollPattern.Pattern, out var pattern) &&
                pattern is ScrollPattern scroll && scroll.Current.VerticallyScrollable) return scroll;
        }
        return null;
    }

    internal static bool TryReadNexusModId(string instance, out long modId)
    {
        // IDs retain the original archive's version even after Vortex replaces
        // the installed file. Never require that version to equal the live one.
        var modern = Regex.Matches(instance, @" (?<id>[1-9]\d*) (?=\S+ \d{4}-\d{2}-\d{2}T\d{2}-\d{2}Z [A-Za-z0-9_-]+$)");
        var legacy = Regex.Matches(instance, @"-(?<id>[1-9]\d{2,})(?=-\d[A-Za-z0-9.]*(?:-[A-Za-z0-9.]+)*-\d{10}$)");
        var matches = modern.Count > 0 ? modern : legacy;
        modId = 0;
        return matches.Count == 1 && long.TryParse(matches[0].Groups["id"].Value, out modId) && modId > 0;
    }

    public static void RequestUpdateCheck(VortexWindow approvedWindow)
    {
        var (window, button) = FindUpdateButton();
        RequireSameWindow(approvedWindow, window);
        button.Invoke();
    }

    public static (VortexWindow Window, bool AlreadyInstalled) PreviewModUpdate(ModUpdateTarget target)
    {
        var (window, root) = FindCyberpunkWindow();
        if (IsUpdateInstalled(root, target)) return (window, true);
        if (TryFindModUpdate(root, target, out var reason) is not null) return (window, false);

        // Vortex virtualizes the Mods table, so an update button can be absent
        // from the accessibility tree even when its mod is installed.
        var filter = Preview(UpdateSearchText(target));
        RequireSameWindow(window, filter.Window);
        if (filter.Before == filter.After) throw new InvalidOperationException(reason);
        Apply(filter);

        var wait = Stopwatch.StartNew();
        do
        {
            Thread.Sleep(125);
            var (currentWindow, currentRoot) = FindCyberpunkWindow();
            RequireSameWindow(window, currentWindow);
            if (IsUpdateInstalled(currentRoot, target)) return (window, true);
            if (TryFindModUpdate(currentRoot, target, out reason) is not null) return (window, false);
        } while (wait.Elapsed < TimeSpan.FromSeconds(3));

        throw new InvalidOperationException(reason);
    }

    public static void RequestModUpdate(VortexWindow approvedWindow, ModUpdateTarget target)
    {
        var (window, button) = FindModUpdate(target);
        RequireSameWindow(approvedWindow, window);
        if (!IsVisible(button))
        {
            if (button.GetCurrentPattern(ScrollItemPattern.Pattern) is ScrollItemPattern scroll)
                scroll.ScrollIntoView();
            if (!SpinWait.SpinUntil(() => IsVisible(button), TimeSpan.FromSeconds(2)))
                throw new InvalidOperationException("The update button is offscreen. Scroll to the mod in Vortex, then retry.");
        }
        (window, button) = FindModUpdate(target);
        RequireSameWindow(approvedWindow, window);
        if (!IsVisible(button))
            throw new InvalidOperationException("The update button moved offscreen. Scroll to the mod in Vortex, then retry.");
        ((InvokePattern)button.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
    }

    public static void OpenInstallFromFile(VortexWindow approvedWindow)
    {
        var (window, button) = FindToolbarButton("Install From File");
        RequireSameWindow(approvedWindow, window);
        button.Invoke();
    }

    public static void SubmitBatchArchive(string archive, CancellationToken token)
    {
        var (window, root) = FindCyberpunkWindow();
        var dialogName = new PropertyCondition(AutomationElement.NameProperty, "Select archive");
        AutomationElement[] Pickers() => root.FindAll(TreeScope.Descendants, dialogName).Cast<AutomationElement>()
            .Where(element => IsVisible(element) && element.Current.ClassName == "#32770" &&
                element.Current.ProcessId == window.ProcessId).ToArray();
        if (Pickers().Length != 0)
            throw new InvalidOperationException("Close the existing Vortex archive picker before installing the batch.");
        token.ThrowIfCancellationRequested();
        OpenInstallFromFile(window);
        var elapsed = Stopwatch.StartNew();
        while (elapsed.Elapsed < TimeSpan.FromSeconds(6))
        {
            token.ThrowIfCancellationRequested();
            var dialogs = Pickers();
            if (dialogs.Length > 1) break;
            if (dialogs.Length == 1)
            {
                var dialog = dialogs[0];
                var edit = FindNativeControl(dialog, "1148", "Edit");
                var open = FindNativeControl(dialog, "1", "Button");
                if (edit != IntPtr.Zero && open != IntPtr.Zero)
                {
                    token.ThrowIfCancellationRequested();
                    if (SendMessageTimeout(edit, 0x000C, IntPtr.Zero, archive, 2, 1500, out var result) == IntPtr.Zero ||
                        result == IntPtr.Zero ||
                        !PostMessage((IntPtr)dialog.Current.NativeWindowHandle, 0x0111, (IntPtr)1, open))
                        throw new InvalidOperationException("Could not submit the exact archive to Vortex.");
                    return;
                }
            }
            token.WaitHandle.WaitOne(200);
        }
        throw new InvalidOperationException("Vortex's archive picker could not be verified. No archive was submitted.");
    }

    private static IntPtr FindNativeControl(AutomationElement dialog, string id, string className)
    {
        var condition = new PropertyCondition(AutomationElement.AutomationIdProperty, id);
        var matches = dialog.FindAll(TreeScope.Descendants, condition).Cast<AutomationElement>()
            .Where(element => IsVisible(element) && element.Current.IsEnabled && element.Current.ClassName == className)
            .Select(element => (IntPtr)element.Current.NativeWindowHandle).ToArray();
        return matches.Length == 1 ? matches[0] : IntPtr.Zero;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr wParam,
        string text, uint flags, uint timeoutMs, out IntPtr result);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    public static bool IsUpdateInstalled(VortexWindow approvedWindow, ModUpdateTarget target)
    {
        var (window, root) = FindCyberpunkWindow();
        RequireSameWindow(approvedWindow, window);
        return IsUpdateInstalled(root, target);
    }

    public static bool CheckInstallProgress(VortexWindow approvedWindow, ModUpdateTarget target)
    {
        var (window, root) = FindCyberpunkWindow();
        RequireSameWindow(approvedWindow, window);
        if (IsUpdateInstalled(root, target)) return true;

        // Vortex can clear the filter or virtualize the row again after an install.
        // Restore only a cleared filter; don't overwrite a different user search.
        var filter = FindNameFilter(root);
        if (filter is not null &&
            (filter.Current.Value.Length == 0 || filter.Current.Value == target.Name) &&
            filter.Current.Value != UpdateSearchText(target))
            SetFilter(filter, UpdateSearchText(target));
        return false; // The table updates asynchronously; verify on the next poll.
    }

    internal static string UpdateSearchText(ModUpdateTarget target)
    {
        // Some Nexus file labels include the installed version and change to
        // the candidate version after replacement. Search by the stable part;
        // the result still has to match the exact Vortex instance ID.
        foreach (var suffix in new[] { " " + target.Installed, " v" + target.Installed })
        {
            if (target.Name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                var stem = target.Name[..^suffix.Length].TrimEnd();
                if (stem.Length > 0) return stem;
            }
        }
        return target.Name;
    }

    private static bool IsUpdateInstalled(AutomationElement root, ModUpdateTarget target)
    {
        // A successful update removes the update/changelog buttons. The row's
        // dependency control still carries the exact Vortex instance ID.
        var id = new PropertyCondition(AutomationElement.AutomationIdProperty, "btn-meta-data-" + target.InstanceId);
        var rows = root.FindAll(TreeScope.Descendants, id).Cast<AutomationElement>()
            .Select(control => FindAncestor(control, "xtr"))
            .OfType<AutomationElement>()
            .Where(row => InVisibleModsPage(row))
            .Distinct()
            .ToArray();
        if (rows.Length != 1) return false;

        return VersionTextMatches(RowCellText(rows[0], "cell-version"), target.Candidate);
    }

    private static string? RowCellText(AutomationElement row, string className)
    {
        var walker = TreeWalker.RawViewWalker;
        string? text = null;
        for (var cell = walker.GetFirstChild(row); cell is not null; cell = walker.GetNextSibling(cell))
        {
            if (!HasClass(cell, className)) continue;
            if (text is not null) return null;
            text = cell.Current.Name;
        }
        return text;
    }

    internal static bool VersionTextMatches(string? text, string version) =>
        text == version || (text?.StartsWith(version + " (", StringComparison.Ordinal) ?? false);

    private static AutomationElement? FindAncestor(AutomationElement control, string className)
    {
        var walker = TreeWalker.RawViewWalker;
        for (var parent = walker.GetParent(control); parent is not null; parent = walker.GetParent(parent))
        {
            if (HasClass(parent, className)) return parent;
        }
        return null;
    }

    private static (VortexWindow Window, AutomationElement Button) FindModUpdate(ModUpdateTarget target)
    {
        var (window, root) = FindCyberpunkWindow();
        var button = TryFindModUpdate(root, target, out var reason)
            ?? throw new InvalidOperationException(reason);
        return (window, button);
    }

    private static AutomationElement? TryFindModUpdate(AutomationElement root, ModUpdateTarget target, out string reason)
    {
        var condition = new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
            new PropertyCondition(AutomationElement.AutomationIdProperty, "btn-version-" + target.InstanceId));
        var matches = root.FindAll(TreeScope.Descendants, condition).Cast<AutomationElement>()
            .Where(InVisibleModsPage).ToArray();
        if (matches.Length == 1)
        {
            var button = matches[0];
            if (button.Current.IsEnabled &&
                button.Current.Name == $"Mod can be updated (Current version: {target.Candidate})" &&
                MatchesUpdateRow(button, target) &&
                button.TryGetCurrentPattern(InvokePattern.Pattern, out _))
            {
                reason = "";
                return button;
            }

            reason = $"Vortex shows a different or unavailable update for {target.Name}. "
                + "Check the live installed and offered versions. If they changed, open a fresh Vortex backup.";
        }
        else
        {
            reason = $"Vortex did not expose a unique update button for {target.Name}. "
                + "Check for other active table filters or collapsed groups, and make sure the Version column is visible. "
                + "If the mod was replaced or already updated, open a fresh backup.";
        }
        return null;
    }

    private static bool MatchesUpdateRow(AutomationElement button, ModUpdateTarget target)
    {
        var walker = TreeWalker.RawViewWalker;
        var versionCell = walker.GetParent(button);
        while (versionCell is not null && !HasClass(versionCell, "cell-version"))
            versionCell = walker.GetParent(versionCell);
        if (versionCell is null ||
            !versionCell.Current.Name.StartsWith(target.Installed + " ", StringComparison.Ordinal) ||
            !InVisibleModsPage(versionCell)) return false;

        var row = walker.GetParent(versionCell);
        if (row is null || !HasClass(row, "xtr")) return false;
        var name = new PropertyCondition(AutomationElement.NameProperty, target.Name);
        return row.FindAll(TreeScope.Descendants, name).Cast<AutomationElement>()
            .Any(cell => HasClass(cell, "cell-name"));
    }

    private static void RequireSameWindow(VortexWindow approvedWindow, VortexWindow currentWindow)
    {
        if (currentWindow != approvedWindow)
        {
            throw new InvalidOperationException("The Vortex window changed after the preview.");
        }
    }

    private static (VortexWindow Window, InvokePattern Button) FindUpdateButton() =>
        FindToolbarButton("Check for Updates");

    private static (VortexWindow Window, InvokePattern Button) FindToolbarButton(string label)
    {
        var (window, root) = FindCyberpunkWindow();
        var condition = new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
            new PropertyCondition(AutomationElement.NameProperty, label));
        var buttons = root.FindAll(TreeScope.Descendants, condition).Cast<AutomationElement>()
            .Where(button => IsVisible(button) && button.Current.IsEnabled && IsModsToolbarButton(button))
            .ToArray();

        if (buttons.Length != 1 ||
            !buttons[0].TryGetCurrentPattern(InvokePattern.Pattern, out var pattern) ||
            pattern is not InvokePattern invoke)
        {
            throw new InvalidOperationException(
                $"Could not identify an enabled {label} button on the Mods toolbar. Open Mods and make the button visible.");
        }

        return (window, invoke);
    }

    private static bool IsModsToolbarButton(AutomationElement button)
    {
        var inToolbar = false;
        for (var parent = TreeWalker.RawViewWalker.GetParent(button); parent is not null;
            parent = TreeWalker.RawViewWalker.GetParent(parent))
        {
            var properties = parent.Current;
            if (properties.AutomationId == "page-Mods") return inToolbar && IsVisible(parent);
            if (properties.ClassName.Split(' ').Contains("nxm-toolbar")) inToolbar = true;
        }
        return false;
    }

    private static (VortexWindow Window, AutomationElement Root) FindCyberpunkWindow()
    {
        var windows = new List<VortexWindow>();
        foreach (var process in Process.GetProcessesByName("Vortex"))
        {
            using (process)
            {
                var handle = process.MainWindowHandle;
                if (handle != IntPtr.Zero && process.MainWindowTitle == "Vortex")
                {
                    windows.Add(new(process.Id, handle));
                }
            }
        }

        if (windows.Count != 1)
        {
            throw new InvalidOperationException("Expected exactly one open Vortex main window.");
        }

        var window = windows[0];
        var root = AutomationElement.FromHandle(window.Handle);
        var gameLabel = new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text),
            new PropertyCondition(AutomationElement.NameProperty, "Cyberpunk 2077"));
        if (!root.FindAll(TreeScope.Descendants, gameLabel).Cast<AutomationElement>().Any(IsVisible))
        {
            throw new InvalidOperationException("Switch Vortex to Cyberpunk 2077 first.");
        }

        return (window, root);
    }

    private static (VortexWindow Window, ValuePattern Value) FindFilter()
    {
        var (window, root) = FindCyberpunkWindow();
        var value = FindNameFilter(root) ??
            throw new InvalidOperationException("Could not identify a unique editable Mod Name filter. Open the Mods tab and make the Mod Name column visible.");
        return (window, value);
    }

    private static ValuePattern? FindNameFilter(AutomationElement root)
    {
        var inputs = NameFilterInputs(root);

        if (inputs.Length != 1 ||
            !inputs[0].TryGetCurrentPattern(ValuePattern.Pattern, out var pattern) ||
            pattern is not ValuePattern value || value.Current.IsReadOnly)
        {
            return null;
        }

        return value;
    }

    private static AutomationElement[] NameFilterInputs(AutomationElement root) =>
        root.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit))
            .Cast<AutomationElement>()
            .Where(edit => IsVisible(edit) && edit.Current.IsEnabled && IsModNameFilter(edit) && InVisibleModsPage(edit))
            .ToArray();

    private static bool IsVisible(AutomationElement element) => !element.Current.IsOffscreen;

    private static bool HasClass(AutomationElement element, string name) =>
        element.Current.ClassName.Split(' ').Contains(name);

    private static bool InVisibleModsPage(AutomationElement element)
    {
        for (var parent = TreeWalker.RawViewWalker.GetParent(element); parent is not null;
            parent = TreeWalker.RawViewWalker.GetParent(parent))
        {
            if (parent.Current.AutomationId == "page-Mods") return IsVisible(parent);
        }
        return false;
    }

    private static bool IsModNameFilter(AutomationElement edit)
    {
        var inNameColumn = false;
        for (var parent = TreeWalker.RawViewWalker.GetParent(edit); parent is not null;
            parent = TreeWalker.RawViewWalker.GetParent(parent))
        {
            var properties = parent.Current;
            if (properties.AutomationId == "table-mods") return inNameColumn;
            if (properties.ClassName.Split(' ').Contains("header-name")) inNameColumn = true;
        }
        return false;
    }
}
