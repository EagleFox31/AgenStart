using System.Reflection;
using System.Text;
using AgenStart.Application.Installation;

namespace AgenStart.Desktop.Services;

/// <summary>Builds a prefilled GitHub issue for a setup report, carrying only non-personal facts.</summary>
public static class ReportIssueLink
{
    public const string RepositoryUrl = "https://github.com/EagleFox31/AgenStart";

    public static string AppVersion { get; } =
        typeof(ReportIssueLink).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? "unknown";

    /// <summary>
    /// Version, outcome counts, then each unsuccessful item as catalogue id, state, status and diagnostic code.
    /// Engine messages are left out on purpose: they can hold local paths or account names.
    /// </summary>
    public static string Build(InstallationReport report, string version)
    {
        var body = new StringBuilder()
            .AppendLine($"AgenStart {version}")
            .AppendLine($"Windows {Environment.OSVersion.Version}")
            .AppendLine()
            .AppendLine($"Session: {report.State}; succeeded {report.SucceededCount}, failed {report.FailedCount}, skipped {report.SkippedCount}, cancelled {report.CancelledCount}");
        foreach (var item in report.Items.Where(item => item.State != InstallationQueueItemState.Succeeded))
        {
            body.AppendLine($"- {item.ApplicationId}: {item.State}, {item.LastOperationStatus?.ToString() ?? "-"}, {item.DiagnosticCode ?? "-"}");
        }

        body.AppendLine().AppendLine("What happened:");
        var title = Uri.EscapeDataString($"Setup report: {report.FailedCount} failed");
        return $"{RepositoryUrl}/issues/new?title={title}&body={Uri.EscapeDataString(body.ToString())}";
    }
}
