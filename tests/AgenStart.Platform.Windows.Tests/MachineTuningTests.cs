using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using AgenStart.Platform.Windows.Tuning;
using AgenStart.Tuning;

namespace AgenStart.Platform.Windows.Tests;

/// <summary>Pure checks only: nothing here elevates, writes HKLM, runs DISM or creates a restore point.</summary>
public sealed class MachineTuningTests
{
    [Theory]
    [InlineData(TuningScope.User, RegistryHive.CurrentUser, true)]
    [InlineData(TuningScope.User, RegistryHive.LocalMachine, false)]
    [InlineData(TuningScope.Machine, RegistryHive.LocalMachine, true)]
    [InlineData(TuningScope.Machine, RegistryHive.CurrentUser, false)]
    public void Each_writer_scope_accepts_only_its_own_hive(TuningScope scope, RegistryHive hive, bool expected) =>
        Assert.Equal(expected, WindowsTuningStateWriter.Accepts(scope, hive));

    [Fact]
    [SupportedOSPlatform("windows")]
    public void User_scope_writer_refuses_an_optional_feature_before_running_anything()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only");
        Assert.Throws<NotSupportedException>(() => new WindowsTuningStateWriter().SetOptionalFeature("VirtualMachinePlatform", true));
    }

    [Fact]
    [SupportedOSPlatform("windows")]
    public void User_scope_writer_refuses_a_service_start_type_before_running_anything()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only");
        Assert.Throws<NotSupportedException>(() => new WindowsTuningStateWriter().SetServiceStartType("SysMain", "disabled"));
    }

    [Fact]
    [SupportedOSPlatform("windows")]
    public void User_scope_writer_refuses_a_scheduled_task_before_running_anything()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only");
        Assert.Throws<NotSupportedException>(() => new WindowsTuningStateWriter().SetScheduledTaskEnabled(@"\Microsoft\Windows\Feedback\Siuf\DmClient", false));
    }

    [Theory]
    [InlineData(true, "/ENABLE")]
    [InlineData(false, "/DISABLE")]
    public void Scheduled_task_arguments_pass_the_path_as_one_argument(bool enabled, string expected) =>
        Assert.Equal(["/Change", "/TN", @"\Microsoft\Windows\Application Experience\ProgramDataUpdater", expected],
            WindowsTuningStateWriter.ScheduledTaskArguments(@"\Microsoft\Windows\Application Experience\ProgramDataUpdater", enabled));

    [Theory]
    [InlineData(@"Microsoft\Windows\Task")]
    [InlineData(@"\Microsoft\..\Task")]
    [InlineData(@"\Task"" /RU SYSTEM")]
    [InlineData(@"\Folder\\Task")]
    [InlineData(@"\Task&calc")]
    public void Scheduled_task_arguments_refuse_an_unsafe_path(string path) =>
        Assert.Throws<ArgumentException>(() => WindowsTuningStateWriter.ScheduledTaskArguments(path, false));

    [Theory]
    [InlineData("automatic", "auto")]
    [InlineData("delayed-automatic", "delayed-auto")]
    [InlineData("manual", "demand")]
    [InlineData("disabled", "disabled")]
    public void Service_control_arguments_map_each_start_type(string startType, string expected) =>
        Assert.Equal(["config", "SysMain", "start=", expected], WindowsTuningStateWriter.ServiceControlArguments("SysMain", startType));

    [Theory]
    [InlineData("SysMain start= boot", "disabled")]
    [InlineData("a\"b", "disabled")]
    [InlineData("", "disabled")]
    [InlineData("SysMain", "boot")]
    public void An_unsafe_service_or_start_type_never_reaches_sc(string service, string startType) =>
        Assert.Throws<ArgumentException>(() => WindowsTuningStateWriter.ServiceControlArguments(service, startType));

    [Fact]
    public void Dism_arguments_enable_with_parents_and_never_restart()
    {
        Assert.Equal(["/Online", "/Enable-Feature", "/FeatureName:Microsoft-Windows-Subsystem-Linux", "/All", "/NoRestart", "/Quiet"],
            WindowsTuningStateWriter.DismArguments("Microsoft-Windows-Subsystem-Linux", enabled: true));
        Assert.Equal(["/Online", "/Disable-Feature", "/FeatureName:VirtualMachinePlatform", "/NoRestart", "/Quiet"],
            WindowsTuningStateWriter.DismArguments("VirtualMachinePlatform", enabled: false));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Feature /Remove-Package")]
    [InlineData("a\"b")]
    [InlineData("x&y")]
    public void An_unsafe_feature_name_never_reaches_dism(string feature) =>
        Assert.Throws<ArgumentException>(() => WindowsTuningStateWriter.DismArguments(feature, enabled: true));

    [Fact]
    [SupportedOSPlatform("windows")]
    public void Only_administrators_or_system_are_trusted_owners()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only");
        Assert.True(MachineTuningDirectory.IsTrustedOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null)));
        Assert.True(MachineTuningDirectory.IsTrustedOwner(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null)));
        Assert.False(MachineTuningDirectory.IsTrustedOwner(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null)));
        Assert.False(MachineTuningDirectory.IsTrustedOwner(null));
    }

    [Theory]
    [InlineData(WellKnownSidType.BuiltinUsersSid, FileSystemRights.CreateFiles, true)]
    [InlineData(WellKnownSidType.AuthenticatedUserSid, FileSystemRights.Modify, true)]
    [InlineData(WellKnownSidType.WorldSid, FileSystemRights.Delete, true)]
    [InlineData(WellKnownSidType.BuiltinUsersSid, FileSystemRights.ReadAndExecute, false)]
    [InlineData(WellKnownSidType.BuiltinAdministratorsSid, FileSystemRights.FullControl, false)]
    [SupportedOSPlatform("windows")]
    public void A_folder_is_refused_when_standard_accounts_may_write_to_it(WellKnownSidType account, FileSystemRights rights, bool refused)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only");
        var security = new DirectorySecurity();
        security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(account, null), rights, AccessControlType.Allow));
        Assert.Equal(refused, MachineTuningDirectory.LetsStandardUsersWrite(security.GetAccessRules(true, true, typeof(SecurityIdentifier))));
    }

    [Fact]
    [SupportedOSPlatform("windows")]
    public void A_deny_rule_for_standard_users_is_not_a_write_right()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only");
        var security = new DirectorySecurity();
        security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), FileSystemRights.Write, AccessControlType.Deny));
        Assert.False(MachineTuningDirectory.LetsStandardUsersWrite(security.GetAccessRules(true, true, typeof(SecurityIdentifier))));
    }

    [Fact]
    [SupportedOSPlatform("windows")]
    public void A_folder_a_standard_user_created_is_refused()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows() && !Environment.IsPrivilegedProcess, "needs a non-elevated Windows run");
        var root = Path.Combine(Path.GetTempPath(), "agenstart-machine-dir", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "AgenStart"));
        try
        {
            Assert.Throws<UnauthorizedAccessException>(() => MachineTuningDirectory.Prepare(root));
            Assert.False(Directory.Exists(Path.Combine(root, "AgenStart", "tuning")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
