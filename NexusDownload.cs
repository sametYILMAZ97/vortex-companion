using System.Diagnostics;
using System.Globalization;
using System.Windows.Automation;

namespace VortexCompanion;

internal static class NexusDownload
{
    private static readonly string[] Browsers = ["brave", "chrome", "msedge", "firefox"];

    public static bool TryStartFreeDownload(ModUpdateTarget target, CancellationToken cancellationToken = default,
        bool manual = false) => TryClick(() => FindFreeButtons(target, manual), cancellationToken);

    private static bool TryClick(Func<IReadOnlyList<AutomationElement>> find, CancellationToken cancellationToken)
    {
        var elapsed = Stopwatch.StartNew();
        do
        {
            cancellationToken.ThrowIfCancellationRequested();
            var matches = find();
            if (matches.Count > 1)
                throw new InvalidOperationException("Multiple matching Nexus pages are open. Use Slow download in the intended tab.");
            if (matches.Count == 1 && matches[0].TryGetCurrentPattern(InvokePattern.Pattern, out var pattern) &&
                pattern is InvokePattern button)
            {
                cancellationToken.ThrowIfCancellationRequested();
                button.Invoke();
                return true;
            }
            cancellationToken.WaitHandle.WaitOne(350);
        } while (elapsed.Elapsed < TimeSpan.FromSeconds(8));

        return false;
    }

    public static void OpenManualFilePage(ModUpdateTarget target) =>
        Process.Start(new ProcessStartInfo(FormattableString.Invariant(
            $"https://www.nexusmods.com/cyberpunk2077/mods/{target.NexusModId}?tab=files&file_id={target.NexusFileId}&nmm=0"))
        { UseShellExecute = true })?.Dispose();

    internal static IReadOnlyList<AutomationElement> FindFreeButtons(ModUpdateTarget target, bool manual = false)
        => FindFreeButtons((address, _) => MatchesPage(address, target, manual));

    public static HashSet<string> ExistingDocuments(long modId) =>
        Documents().Where(document => IsModManagerFile(document.Address, modId))
            .Select(document => DocumentKey(document.Element)).ToHashSet(StringComparer.Ordinal);

    public static bool TryClickNewPage(long modId, HashSet<string> existing, CancellationToken token) =>
        TryClick(() => FindFreeButtons((address, document) =>
            IsModManagerFile(address, modId) && !existing.Contains(DocumentKey(document))), token);

    private static string DocumentKey(AutomationElement document) =>
        $"{document.Current.ProcessId}:{string.Join(",", document.GetRuntimeId())}";

    private static IReadOnlyList<AutomationElement> FindFreeButtons(Func<string, AutomationElement, bool> matchesPage)
    {
        var matches = new List<AutomationElement>();
        var slowButton = new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
            new PropertyCondition(AutomationElement.NameProperty, "Slow download"));
        foreach (var (document, address) in Documents())
        {
            try
            {
                if (document.Current.IsOffscreen || !matchesPage(address, document)) continue;
                foreach (AutomationElement control in document.FindAll(TreeScope.Descendants, slowButton))
                    if (!control.Current.IsOffscreen && control.Current.IsEnabled) matches.Add(control);
            }
            catch (ElementNotAvailableException) { /* The tab navigated. */ }
        }
        return matches;
    }

    private static List<(AutomationElement Element, string Address)> Documents()
    {
        var matches = new List<(AutomationElement, string)>();
        var documentType = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document);
        foreach (var browser in Browsers)
        foreach (var process in Process.GetProcessesByName(browser))
        {
            using (process)
            {
                if (process.MainWindowHandle == IntPtr.Zero) continue;
                try
                {
                    var window = AutomationElement.FromHandle(process.MainWindowHandle);
                    foreach (AutomationElement document in window.FindAll(TreeScope.Descendants, documentType))
                    {
                        if (document.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern) &&
                            pattern is ValuePattern address)
                            matches.Add((document, address.Current.Value));
                    }
                }
                catch (ElementNotAvailableException)
                {
                    // The browser can replace its document as the tab loads.
                }
            }
        }
        return matches;
    }

    internal static bool MatchesPage(string address, ModUpdateTarget target, bool manual = false)
        => FileOnPage(address, target.NexusModId, manual ? "0" : "1", requireMode: manual) == target.NexusFileId;

    internal static bool IsModManagerFile(string address, long modId) =>
        FileOnPage(address, modId, "1", requireMode: true) is > 0;

    private static long? FileOnPage(string address, long modId, string modeValue, bool requireMode)
    {
        var expectedPath = "/cyberpunk2077/mods/" + modId.ToString(CultureInfo.InvariantCulture);
        if (!Uri.TryCreate(address, UriKind.Absolute, out var page) ||
            page.Scheme != Uri.UriSchemeHttps || !page.IsDefaultPort || page.UserInfo.Length != 0 ||
            page.Host is not ("www.nexusmods.com" or "nexusmods.com") ||
            !string.Equals(page.AbsolutePath.TrimEnd('/'), expectedPath, StringComparison.OrdinalIgnoreCase)) return null;

        var parameters = page.Query.TrimStart('?').Split('&');
        var modes = parameters.Where(parameter => parameter.StartsWith("nmm=", StringComparison.Ordinal)).ToArray();
        if (modes.Length > 1 || (requireMode && modes.Length != 1) ||
            modes.Any(mode => mode != "nmm=" + modeValue)) return null;
        var fileParameters = parameters
            .Where(parameter => parameter.StartsWith("file_id=", StringComparison.Ordinal)).ToArray();
        return fileParameters.Length == 1 && long.TryParse(fileParameters[0].AsSpan(8),
            NumberStyles.None, CultureInfo.InvariantCulture, out var fileId) && fileId > 0 ? fileId : null;
    }
}
