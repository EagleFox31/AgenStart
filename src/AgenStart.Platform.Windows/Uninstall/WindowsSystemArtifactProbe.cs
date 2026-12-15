using System.Management;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using AgenStart.Uninstall;
using Microsoft.Win32;

namespace AgenStart.Platform.Windows.Uninstall;

/// <summary>
/// Lists scheduled tasks (WMI, <c>MSFT_ScheduledTask</c>) and the firewall rules of the local store (their HKLM
/// definitions) for the planner (design P5b). Read only; an unreadable source is an empty list.
/// </summary>
public sealed class WindowsSystemArtifactProbe : ISystemArtifactProbe
{
    /// <summary>Where Windows keeps the definition of each rule of the local (persistent) store, one value per rule id.</summary>
    public const string FirewallRulesSubKey = @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\FirewallRules";

    [SupportedOSPlatform("windows")]
    public IReadOnlyList<ScheduledTaskEntry> ListScheduledTasks()
    {
        var tasks = new List<ScheduledTaskEntry>();
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\Microsoft\Windows\TaskScheduler", "SELECT TaskPath, TaskName, Actions, Principal FROM MSFT_ScheduledTask");
            using var results = searcher.Get();
            foreach (var task in results)
            {
                using (task)
                {
                    var path = (task["TaskPath"] as string ?? string.Empty) + (task["TaskName"] as string ?? string.Empty);
                    if (path.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var executables = new List<string>();
                    var other = false;
                    var stamp = new List<string> { (task["Principal"] as ManagementBaseObject)?["UserId"] as string ?? string.Empty };
                    foreach (var action in task["Actions"] as ManagementBaseObject[] ?? [])
                    {
                        if (action.ClassPath.ClassName != "MSFT_TaskExecAction" || action["Execute"] is not string execute)
                        {
                            other = true;
                            stamp.Add(action.ClassPath.ClassName);
                            continue;
                        }

                        executables.Add(Environment.ExpandEnvironmentVariables(execute.Trim().Trim('"')));
                        stamp.Add(execute + "|" + action["Arguments"]);
                    }

                    tasks.Add(new ScheduledTaskEntry(path, executables, other || executables.Count == 0, string.Join('\n', stamp)));
                }
            }
        }
        catch (Exception exception) when (exception is ManagementException or COMException or UnauthorizedAccessException or InvalidCastException or NotSupportedException)
        {
            return [];
        }

        return tasks;
    }

    [SupportedOSPlatform("windows")]
    public IReadOnlyList<FirewallRuleEntry> ListFirewallRules()
    {
        try
        {
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var rules = machine.OpenSubKey(FirewallRulesSubKey);
            return rules is null
                ? []
                : rules.GetValueNames().Select(id => rules.GetValue(id) is string data ? ParseFirewallRule(id, data) : null).OfType<FirewallRuleEntry>().ToList();
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return [];
        }
    }

    /// <summary>
    /// Reads one rule definition (<c>v2.x|Action=Allow|Dir=In|App=...|EmbedCtxt=...|</c>). A rule with a resource group
    /// (<c>EmbedCtxt=@...</c>, a Windows group) or an app container (<c>AppPkgId=</c>) is a system rule.
    /// </summary>
    public static FirewallRuleEntry ParseFirewallRule(string id, string data)
    {
        string? Field(string name) => data.Split('|').Where(part => part.StartsWith(name + "=", StringComparison.OrdinalIgnoreCase)).Select(part => part[(name.Length + 1)..]).FirstOrDefault();
        var app = Field("App");
        return new FirewallRuleEntry(
            id,
            string.IsNullOrWhiteSpace(app) ? null : Environment.ExpandEnvironmentVariables(app),
            Field("EmbedCtxt")?.StartsWith('@') == true || Field("AppPkgId") is not null,
            data);
    }
}
