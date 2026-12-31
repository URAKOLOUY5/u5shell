using System;
using System.IO;

namespace u5shell;

internal static class CrashReport
{
    internal static string FileName(Guid id) =>
        Path.Combine(Path.GetTempPath(), "u5shell-" + id.ToString("N") + ".txt");

    // Keep exception messages, stack traces, and local paths out of the URL.
    internal static string IssueUrl(bool startup, string version, string build)
    {
        var title = startup ? "u5shell failed to start" : "u5shell crashed";
        var body = $"u5shell {version}\nWindows build {build}\n\nWhat I was doing before the failure:\n\n" +
            "Steps to reproduce:\n\nError details (remove any private information before pasting):\n";
        return "https://github.com/URAKOLOUY5/u5shell/issues/new?title=" +
            Uri.EscapeDataString(title) + "&body=" + Uri.EscapeDataString(body);
    }
}
