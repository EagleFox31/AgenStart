using AgenStart.Platform.Windows.Uninstall;

namespace AgenStart.Platform.Windows.Tests;

// Only the pure parts are tested: nothing here lists, exports or deletes a real task or firewall rule.
public sealed class SystemLeftoverAdapterTests
{
    [Fact]
    public void Schtasks_gets_the_task_path_as_one_argument()
    {
        Assert.Equal(["/query", "/tn", @"\Acme Sync\Update", "/xml"], SystemLeftoverRemover.TaskArguments(@"\Acme Sync\Update", delete: false));
        Assert.Equal(["/delete", "/tn", @"\Acme Sync\Update", "/f"], SystemLeftoverRemover.TaskArguments(@"\Acme Sync\Update", delete: true));
    }

    [Fact]
    public void A_firewall_backup_is_a_reg_file_that_recreates_the_same_value()
    {
        var backup = SystemLeftoverRemover.FirewallBackup("{R1}", @"v2.33|Action=Allow|App=C:\Program Files\Acme\a.exe|Name=Say ""hi""|");

        Assert.StartsWith("Windows Registry Editor Version 5.00\r\n\r\n[HKEY_LOCAL_MACHINE\\SYSTEM\\CurrentControlSet\\Services\\SharedAccess\\Parameters\\FirewallPolicy\\FirewallRules]\r\n", backup, StringComparison.Ordinal);
        Assert.EndsWith("\"{R1}\"=\"v2.33|Action=Allow|App=C:\\\\Program Files\\\\Acme\\\\a.exe|Name=Say \\\"hi\\\"|\"\r\n", backup, StringComparison.Ordinal);
    }

    [Fact]
    public void A_firewall_rule_yields_its_program_and_whether_Windows_owns_it()
    {
        var rule = WindowsSystemArtifactProbe.ParseFirewallRule("{R1}", @"v2.33|Action=Allow|Dir=In|App=C:\Program Files\Acme\a.exe|Name=Acme|");
        var system = WindowsSystemArtifactProbe.ParseFirewallRule("{R2}", @"v2.33|Action=Allow|App=C:\x.exe|EmbedCtxt=@FirewallAPI.dll,-1|");
        var store = WindowsSystemArtifactProbe.ParseFirewallRule("{R3}", @"v2.33|AppPkgId=S-1-15-2-1|");

        Assert.Equal(@"C:\Program Files\Acme\a.exe", rule.ProgramPath);
        Assert.False(rule.SystemGroup);
        Assert.Equal("{R1}", rule.Id);
        Assert.True(system.SystemGroup);
        Assert.True(store.SystemGroup);
        Assert.Null(store.ProgramPath);
    }
}
