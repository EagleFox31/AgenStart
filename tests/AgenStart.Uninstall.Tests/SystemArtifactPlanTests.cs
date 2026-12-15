using AgenStart.Uninstall;

namespace AgenStart.Uninstall.Tests;

public sealed class SystemArtifactPlanTests
{
    private const string Install = @"C:\Program Files\Acme Sync";
    private const string Exe = Install + @"\sync.exe";

    private static (FakeMachine Machine, InstalledProgram Program, InstalledProgram[] Others) Scenario()
    {
        var machine = new FakeMachine();
        machine.Files.File(Exe, 5_000_000);
        var program = Programs.Create("Acme Sync", "Acme", Install, $@"""{Install}\uninstall.exe""");
        return (machine, program, [Programs.Create("Other", "Other Co", @"C:\Program Files\Other")]);
    }

    [Fact]
    public void A_task_and_a_rule_that_run_the_program_are_proposed_as_elevated_machine_items()
    {
        var (machine, program, others) = Scenario();
        machine.Artifacts.Tasks.Add(new ScheduledTaskEntry(@"\Acme\Update", [Exe], false, "s1"));
        machine.Artifacts.Rules.Add(new FirewallRuleEntry("{R1}", Exe, false, "s2"));

        var plan = machine.Plan(program, others);

        var task = Assert.Single(plan.Leftovers, item => item.Kind == LeftoverKind.ScheduledTask);
        var rule = Assert.Single(plan.Leftovers, item => item.Kind == LeftoverKind.FirewallRule);
        Assert.Equal(@"\Acme\Update", task.Target);
        Assert.Equal(UninstallPlanner.ScheduledTaskRuleId, task.RuleId);
        Assert.Equal("{R1}", rule.Target);
        Assert.Equal(UninstallPlanner.FirewallRuleId, rule.RuleId);
        Assert.True(task.RequiresElevation && rule.RequiresElevation);
    }

    [Fact]
    public void The_fingerprint_follows_the_stamp_but_the_item_id_does_not()
    {
        var (machine, program, others) = Scenario();
        machine.Artifacts.Tasks.Add(new ScheduledTaskEntry(@"\Acme\Update", [Exe], false, "s1"));
        var first = Assert.Single(machine.Plan(program, others).Leftovers, item => item.Kind == LeftoverKind.ScheduledTask);

        machine.Artifacts.Tasks[0] = machine.Artifacts.Tasks[0] with { Stamp = "s2" };
        var second = Assert.Single(machine.Plan(program, others).Leftovers, item => item.Kind == LeftoverKind.ScheduledTask);

        Assert.Equal(first.ItemId, second.ItemId);
        Assert.NotEqual(first.Fingerprint, second.Fingerprint);
    }

    [Fact]
    public void Tasks_and_rules_outside_the_program_or_under_Windows_are_never_proposed()
    {
        var (machine, program, others) = Scenario();
        machine.Artifacts.Tasks.Add(new ScheduledTaskEntry(@"\Sys", [@"C:\Windows\System32\cmd.exe"], false, "s"));
        machine.Artifacts.Tasks.Add(new ScheduledTaskEntry(@"\Mixed", [Exe, @"D:\Elsewhere\x.exe"], false, "s"));
        machine.Artifacts.Tasks.Add(new ScheduledTaskEntry(@"\Com", [Exe], true, "s"));
        machine.Artifacts.Tasks.Add(new ScheduledTaskEntry(@"\Empty", [], false, "s"));
        machine.Artifacts.Rules.Add(new FirewallRuleEntry("{Any}", null, false, "s"));
        machine.Artifacts.Rules.Add(new FirewallRuleEntry("{Elsewhere}", @"D:\Elsewhere\x.exe", false, "s"));

        var plan = machine.Plan(program, others);

        Assert.DoesNotContain(plan.Leftovers, item => item.Kind is LeftoverKind.ScheduledTask or LeftoverKind.FirewallRule);
        Assert.DoesNotContain(plan.Skipped, skip => skip.Kind is LeftoverKind.ScheduledTask or LeftoverKind.FirewallRule);
    }

    [Fact]
    public void Microsoft_tasks_system_group_rules_and_odd_names_are_skipped_as_forbidden()
    {
        var (machine, program, others) = Scenario();
        machine.Artifacts.Tasks.Add(new ScheduledTaskEntry(@"\Microsoft\Windows\Acme", [Exe], false, "s"));
        machine.Artifacts.Tasks.Add(new ScheduledTaskEntry("Relative", [Exe], false, "s"));
        machine.Artifacts.Rules.Add(new FirewallRuleEntry("{Sys}", Exe, true, "s"));
        machine.Artifacts.Rules.Add(new FirewallRuleEntry("a'b", Exe, false, "s"));

        var plan = machine.Plan(program, others);

        Assert.DoesNotContain(plan.Leftovers, item => item.Kind is LeftoverKind.ScheduledTask or LeftoverKind.FirewallRule);
        Assert.Equal(4, plan.Skipped.Count(skip => skip.Reason == SkipReasons.Forbidden && skip.Kind is LeftoverKind.ScheduledTask or LeftoverKind.FirewallRule));
    }

    [Fact]
    public void A_task_that_also_runs_another_program_is_skipped_as_shared()
    {
        var (machine, program, others) = Scenario();
        var nested = Programs.Create("Acme Helper", "Acme", Install + @"\helper");
        machine.Artifacts.Tasks.Add(new ScheduledTaskEntry(@"\Acme\Helper", [Install + @"\helper\h.exe"], false, "s"));

        var plan = machine.Plan(program, [.. others, nested]);

        Assert.DoesNotContain(plan.Leftovers, item => item.Kind == LeftoverKind.ScheduledTask);
        Assert.Contains(plan.Skipped, skip => skip.Kind == LeftoverKind.ScheduledTask && skip.Reason == SkipReasons.Shared);
    }

    [Fact]
    public void Without_a_probe_there_are_no_system_items()
    {
        var (machine, program, others) = Scenario();
        var ports = machine.Ports with { Artifacts = null };

        var plan = new UninstallPlanner(ports, null).Plan(program, [program, .. others], TestRules.Frozen);

        Assert.DoesNotContain(plan.Leftovers, item => item.Kind is LeftoverKind.ScheduledTask or LeftoverKind.FirewallRule);
    }

    [Theory]
    [InlineData(@"\Acme\Update", true)]
    [InlineData(@"\Microsoft\Windows\X", false)]
    [InlineData(@"\microsoft\X", false)]
    [InlineData("Acme", false)]
    [InlineData(@"\Acme\..\Microsoft", false)]
    [InlineData(@"\Acme\\X", false)]
    [InlineData("\\Acme\"X", false)]
    public void Task_paths_are_checked_before_they_reach_a_command_line(string path, bool expected) =>
        Assert.Equal(expected, SystemArtifactNames.IsAcceptableTaskPath(path));

    [Theory]
    [InlineData("{97B5102F-0159-4868-88EF-A887789EA348}", true)]
    [InlineData("TCP-Query-In-Acme", true)]
    [InlineData("", false)]
    [InlineData("a'b", false)]
    [InlineData("a\\b", false)]
    [InlineData("a\"b", false)]
    public void Firewall_ids_are_checked_before_they_reach_a_WMI_query(string id, bool expected) =>
        Assert.Equal(expected, SystemArtifactNames.IsAcceptableFirewallId(id));
}
