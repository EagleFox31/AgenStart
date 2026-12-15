using System.Xml.Linq;
using AgenStart.Core.Catalogue;
using AgenStart.Core.Machine;
using AgenStart.Desktop.Services;
using AgenStart.Desktop.ViewModels.Steps;
using AgenStart.Tuning;

namespace AgenStart.Desktop.Tests;

public sealed class WindowsTuningViewModelTests
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static TuningCatalogue Shipped() => new TuningCatalogueLoader().Load(File.ReadAllText(
        Path.Combine(LocalizationTests.DesktopSourceDirectory(), "..", "..", "docs", "product", "windows-tuning.json")));

    [Fact]
    public void Every_key_the_page_can_show_exists_in_english()
    {
        var english = XDocument.Load(Path.Combine(LocalizationTests.DesktopSourceDirectory(), "Strings", "en.axaml")).Root!
            .Elements(Xaml + "String")
            .Select(element => (string)element.Attribute(Xaml + "Key")!)
            .ToHashSet(StringComparer.Ordinal);

        // The page builds these keys from the catalogue and from enum names, so no constant pins them.
        var keys = Shipped().Settings
            .SelectMany(setting => setting.Recommendations.Select(rule => rule.ReasonKey).Append(setting.TitleKey).Append(setting.ExplanationKey))
            .Concat(Enum.GetNames<TuningStatus>().Select(name => "Tuning.Status." + name))
            .Concat(new[] { RecommendationLevel.Essential, RecommendationLevel.Recommended, RecommendationLevel.Gem, RecommendationLevel.Optional }
                .Select(level => "Tuning.Level." + level))
            .Concat(Enum.GetNames<TuningRisk>().Select(name => "Tuning.Risk." + name))
            .Concat(Enum.GetNames<TuningRestart>().Select(name => "Tuning.Restart." + name))
            .Concat(Enum.GetNames<HardwareAdvice>().Select(name => "Tuning.Advice." + name))
            .Concat(Enum.GetNames<MachineTier>().Select(name => "Tuning.Tier." + name))
            .Concat(Enum.GetNames<TuningActionOutcome>().Select(name => "Tuning.Outcome." + name))
            .Distinct();

        Assert.All(keys, key => Assert.Contains(key, english));
    }

    [Fact]
    public async Task Loading_lists_the_rows_for_the_profile_with_their_status()
    {
        var reader = new FakeReader();
        reader.Registry[@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced\HideFileExt"] = RegistryRead.Dword(0);
        var page = Create(reader, UserProfile.Development);

        await page.RefreshAsync();

        Assert.False(page.IsLoading);
        Assert.False(page.HasFailed);
        Assert.True(page.HasRows);
        var extensions = Assert.Single(page.Rows, row => row.Title == "en:Tuning.Setting.FileExtensions.Title");
        Assert.True(extensions.IsAlreadySet);
        Assert.Equal("en:Tuning.Status.AlreadySet", extensions.StatusText);
        Assert.DoesNotContain(page.Rows, row => row.Title == "en:Tuning.Setting.GameMode.Title");
        Assert.False(page.HasSnapshot);
        Assert.Equal("en:Tuning.Tier.Standard", page.TierText);
    }

    [Fact]
    public async Task A_broken_catalogue_shows_the_failure_notice_and_no_rows()
    {
        var page = new WindowsTuningViewModel(() => throw new InvalidDataException("broken"), new FakeReader(),
            () => null, () => UserProfile.Personal, new ImmediateDispatcher(), new KeyLocalizer());

        await page.RefreshAsync();

        Assert.True(page.HasFailed);
        Assert.False(page.HasRows);
        Assert.False(page.IsLoading);
    }

    [Fact]
    public async Task Domain_and_managed_settings_are_surfaced()
    {
        var reader = new FakeReader { DomainJoined = true };
        reader.Registry[@"Software\Policies\Microsoft\Windows\CloudContent\DisableTailoredExperiencesWithDiagnosticData"] = RegistryRead.Dword(1);
        var page = Create(reader, UserProfile.Personal);

        await page.RefreshAsync();

        Assert.True(page.IsOrganisationManaged);
        Assert.Contains(page.Rows, row => row.IsManaged);
    }

    [Fact]
    public async Task Mdm_enrolment_alone_shows_the_organisation_notice()
    {
        var page = Create(new FakeReader { MdmEnrolled = true }, UserProfile.Personal);

        await page.RefreshAsync();

        Assert.True(page.IsOrganisationManaged);
    }

    [Fact]
    public async Task Startup_programs_are_listed_with_their_state_and_location()
    {
        var reader = new FakeReader
        {
            StartupEntries =
            [
                new StartupEntry("OneDrive", "onedrive.exe /background", StartupLocation.UserRun, Enabled: true),
                new StartupEntry("Updater", "updater.exe", StartupLocation.MachineRun32, Enabled: false)
            ]
        };
        var page = Create(reader, UserProfile.Personal);

        await page.RefreshAsync();

        Assert.True(page.HasStartup);
        Assert.Equal(2, page.Startup.Count);
        Assert.Equal("en:Tuning.Startup.Location.UserRun", page.Startup[0].LocationText);
        Assert.Equal("en:Tuning.Startup.Disabled", page.Startup[1].StateText);
        Assert.False(page.IsStartupUnreadable);
    }

    [Fact]
    public async Task Unreadable_startup_list_says_so_instead_of_showing_nothing()
    {
        var page = Create(new FakeReader { StartupEntries = null }, UserProfile.Personal);

        await page.RefreshAsync();

        Assert.True(page.IsStartupUnreadable);
        Assert.False(page.IsStartupEmpty);
    }

    [Fact]
    public async Task An_unknown_row_carries_the_reason_it_could_not_be_read()
    {
        var reader = new FakeReader();
        reader.Registry[@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced\HideFileExt"] = RegistryRead.Unreadable;
        var page = Create(reader, UserProfile.Personal);

        await page.RefreshAsync();

        Assert.Contains(page.Rows, row => row.UnknownReason == "en:Tuning.Unknown.RegistryUnreadable" && row.HasUnknownReason);
    }

    [Fact]
    public async Task Without_the_experimental_applier_no_row_offers_a_change()
    {
        var reader = new FakeReader();
        reader.Registry[FileExtensions] = RegistryRead.Dword(1);
        var page = Create(reader, UserProfile.Development);

        await page.RefreshAsync();

        Assert.False(page.IsWritingEnabled);
        Assert.All(page.Rows, row => Assert.False(row.CanApply || row.CanRestore || row.IsDrifted));
    }

    [Fact]
    public async Task Apply_then_restore_goes_through_the_journal_and_back_to_the_original()
    {
        var journalDirectory = Path.Combine(Path.GetTempPath(), "agenstart-tuning-vm-" + Guid.NewGuid().ToString("N"));
        try
        {
            var reader = new FakeReader();
            reader.Registry[FileExtensions] = RegistryRead.Dword(1);
            var applier = new TuningApplier(reader, new FakeWriter(reader), new FileTuningJournalStore(journalDirectory));
            var page = Create(reader, UserProfile.Development, applier);
            await page.RefreshAsync();

            var row = Assert.Single(page.Rows, row => row.Title == "en:Tuning.Setting.FileExtensions.Title");
            Assert.True(row.CanApply);
            Assert.False(row.CanRestore);
            row.ApplyCommand!.Execute(null);
            await WaitIdle(page);

            row = Assert.Single(page.Rows, row => row.Title == "en:Tuning.Setting.FileExtensions.Title");
            Assert.Equal(RegistryRead.Dword(0), reader.Registry[FileExtensions]);
            Assert.True(row.IsAlreadySet);
            Assert.False(row.CanApply);
            Assert.True(row.CanRestore);
            Assert.Equal("en:Tuning.Outcome.Applied", row.OutcomeText);

            row.RestoreCommand!.Execute(null);
            await WaitIdle(page);

            row = Assert.Single(page.Rows, row => row.Title == "en:Tuning.Setting.FileExtensions.Title");
            Assert.Equal(RegistryRead.Dword(1), reader.Registry[FileExtensions]);
            Assert.False(row.CanRestore);
            Assert.Equal("en:Tuning.Outcome.Restored", row.OutcomeText);
        }
        finally
        {
            if (Directory.Exists(journalDirectory))
            {
                Directory.Delete(journalDirectory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Startup_rows_turn_off_per_user_entries_and_never_pre_tick_all_users_ones()
    {
        var journalDirectory = Path.Combine(Path.GetTempPath(), "agenstart-tuning-vm-" + Guid.NewGuid().ToString("N"));
        try
        {
            var user = new StartupEntry("OneDrive", "onedrive.exe /background", StartupLocation.UserRun, Enabled: true);
            var machine = new StartupEntry("SecurityHealth", "SecurityHealthSystray.exe", StartupLocation.MachineRun, Enabled: true);
            var reader = new FakeReader { StartupEntries = [user, machine] };
            var elevated = new FakeElevated(exits: [(int)ElevatedTuningExit.Done]);
            var applier = new TuningApplier(reader, new FakeWriter(reader), new FileTuningJournalStore(journalDirectory));
            var page = new WindowsTuningViewModel(Shipped, reader, () => null, () => UserProfile.Development,
                new ImmediateDispatcher(), new KeyLocalizer(), applier, elevated);
            await page.RefreshAsync();

            var machineRow = Assert.Single(page.Startup, row => row.Name == "SecurityHealth");
            Assert.True(machineRow.CanSelect);
            Assert.False(machineRow.IsSelected);
            Assert.False(machineRow.CanApply);

            var userRow = Assert.Single(page.Startup, row => row.Name == "OneDrive");
            Assert.False(userRow.CanSelect);
            userRow.ApplyCommand!.Execute(null);
            await WaitIdle(page);
            var flag = Assert.IsType<byte[]>(reader.Registry[StartupTuning.ApprovedKey + @"Run\OneDrive"].Bytes);
            Assert.False(StartupApproval.IsEnabled(flag));
            Assert.True(Assert.Single(page.Startup, row => row.Name == "OneDrive").CanRestore);

            Assert.Single(page.Startup, row => row.Name == "SecurityHealth").IsSelected = true;
            page.ApplyMachineCommand.Execute(null);
            await WaitIdle(page);
            Assert.Contains(StartupTuning.Setting(machine)!.Id, Assert.Single(elevated.Calls).Ids);
        }
        finally
        {
            if (Directory.Exists(journalDirectory))
            {
                Directory.Delete(journalDirectory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Machine_settings_go_through_one_elevated_batch_and_wait_for_consent_without_a_restore_point()
    {
        var elevated = new FakeElevated(exits: [(int)ElevatedTuningExit.NoRestorePoint, (int)ElevatedTuningExit.Done]);
        var page = new WindowsTuningViewModel(Shipped, new FakeReader(), () => null, () => UserProfile.Development,
            new ImmediateDispatcher(), new KeyLocalizer(), elevated: elevated);
        await page.RefreshAsync();

        Assert.True(page.HasMachineRows);
        Assert.True(Assert.Single(page.Rows, row => row.SettingId == "filesystem.long-paths").IsSelected);
        var wsl = Assert.Single(page.Rows, row => row.SettingId == "features.wsl");
        Assert.True(wsl.CanSelect);
        Assert.False(wsl.IsSelected);
        Assert.DoesNotContain(page.Rows, row => row.CanSelect && row.SettingId == "explorer.show-file-extensions");

        page.ApplyMachineCommand.Execute(null);
        await WaitIdle(page);
        Assert.True(page.NeedsRestorePointConsent);
        Assert.Equal("en:Tuning.Machine.NoRestorePoint", page.MachineOutcomeText);

        page.ContinueWithoutRestorePointCommand.Execute(null);
        await WaitIdle(page);
        Assert.False(page.NeedsRestorePointConsent);
        Assert.Equal("en:Tuning.Machine.Done", page.MachineOutcomeText);
        Assert.Equal(
            [("apply", "filesystem.long-paths", false), ("apply", "filesystem.long-paths", true)],
            elevated.Calls.Select(call => (call.Action, string.Join(",", call.Ids), call.WithoutRestorePoint)));
        Assert.True(Assert.Single(page.Rows, row => row.SettingId == "filesystem.long-paths").CanRestore);
    }

    [Fact]
    public async Task A_declined_uac_prompt_changes_nothing_and_says_so()
    {
        var elevated = new FakeElevated(exits: [null]);
        var page = new WindowsTuningViewModel(Shipped, new FakeReader(), () => null, () => UserProfile.Development,
            new ImmediateDispatcher(), new KeyLocalizer(), elevated: elevated);
        await page.RefreshAsync();

        page.ApplyMachineCommand.Execute(null);
        await WaitIdle(page);

        Assert.Equal("en:Tuning.Machine.Cancelled", page.MachineOutcomeText);
        Assert.False(page.NeedsRestorePointConsent);
        Assert.False(Assert.Single(page.Rows, row => row.SettingId == "filesystem.long-paths").CanRestore);
    }

    [Fact]
    public async Task A_policy_the_helper_wrote_reads_as_set_restorable_and_flagged_not_as_the_organisations()
    {
        const string path = @"SOFTWARE\Policies\Microsoft\Windows\Example";
        var catalogue = Shipped();
        var longPaths = catalogue.Settings.Single(setting => setting.Id == "filesystem.long-paths");
        var policy = longPaths with
        {
            Id = "policy.example",
            Targets = [longPaths.Targets[0] with { Mechanism = TuningMechanism.PolicyValue, Path = path, ValueName = "Flag", Desired = "1" }],
        };
        var reader = new FakeReader();
        reader.Registry[path + @"\Flag"] = RegistryRead.Dword(1);
        var elevated = new FakeElevated(exits: []);
        elevated.Entries.Add(new TuningJournalEntry("policy.example", "registry-value", "HKLM", path, "Flag", null, null, "1"));
        var page = new WindowsTuningViewModel(() => catalogue with { Settings = [.. catalogue.Settings, policy] }, reader, () => null, () => UserProfile.Development,
            new ImmediateDispatcher(), new KeyLocalizer(), elevated: elevated);
        await page.RefreshAsync();

        var row = Assert.Single(page.Rows, row => row.SettingId == "policy.example");
        Assert.Equal("en:Tuning.Status.AlreadySet", row.StatusText);
        Assert.True(row.CanRestore);
        Assert.Equal("en:Tuning.Policy.OrganisationNotice", row.PolicyNotice);
        Assert.Empty(Assert.Single(page.Rows, row => row.SettingId == "filesystem.long-paths").PolicyNotice);

        elevated.Entries.Clear();
        await page.RefreshAsync();
        Assert.Equal("en:Tuning.Status.ManagedByOrganization", Assert.Single(page.Rows, row => row.SettingId == "policy.example").StatusText);
    }

    [Fact]
    public async Task A_drifted_machine_setting_offers_restore_anyway_through_the_helper()
    {
        var elevated = new FakeElevated(exits: [(int)ElevatedTuningExit.Done, (int)ElevatedTuningExit.Drifted, (int)ElevatedTuningExit.Done]);
        var page = new WindowsTuningViewModel(Shipped, new FakeReader(), () => null, () => UserProfile.Development,
            new ImmediateDispatcher(), new KeyLocalizer(), elevated: elevated);
        await page.RefreshAsync();
        page.ApplyMachineCommand.Execute(null);
        await WaitIdle(page);

        Row(page).RestoreCommand!.Execute(null);
        await WaitIdle(page);
        Assert.True(Row(page).IsDrifted);

        Row(page).RestoreAnywayCommand!.Execute(null);
        await WaitIdle(page);
        Assert.False(Row(page).IsDrifted);
        Assert.Equal(
            [("restore", false), ("restore", true)],
            elevated.Calls.Skip(1).Select(call => (call.Action, call.OverwriteDrift)));

        static WindowsTuningRowViewModel Row(WindowsTuningViewModel page) => Assert.Single(page.Rows, row => row.SettingId == "filesystem.long-paths");
    }

    private sealed class FakeElevated(IEnumerable<int?> exits) : IElevatedTuning
    {
        private readonly Queue<int?> _exits = new(exits);

        public List<(string Action, IReadOnlyList<string> Ids, bool WithoutRestorePoint, bool OverwriteDrift)> Calls { get; } = [];

        public int? Run(string action, IReadOnlyList<string> settingIds, bool withoutRestorePoint, bool overwriteDrift = false)
        {
            Calls.Add((action, settingIds, withoutRestorePoint, overwriteDrift));
            var exit = _exits.Dequeue();
            if (exit == (int)ElevatedTuningExit.Done && action == ElevatedTuning.Apply)
            {
                Entries.AddRange(settingIds.Select(id => new TuningJournalEntry(id, "registry-value", "HKLM", null, null, null, null, "1")));
            }

            return exit;
        }

        public List<TuningJournalEntry> Entries { get; } = [];

        public IReadOnlyList<TuningJournalEntry> JournalEntries() => Entries;
    }

    private const string FileExtensions = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced\HideFileExt";

    private static async Task WaitIdle(WindowsTuningViewModel page)
    {
        for (var i = 0; i < 200 && page.IsLoading; i++)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        await page.RefreshAsync();
    }

    private static WindowsTuningViewModel Create(FakeReader reader, UserProfile profile, TuningApplier? applier = null) =>
        new(Shipped, reader, () => null, () => profile, new ImmediateDispatcher(), new KeyLocalizer(), applier);

    private sealed class FakeWriter(FakeReader reader) : ITuningStateWriter
    {
        public void WriteRegistryDword(RegistryHive hive, string path, string valueName, uint value) =>
            reader.Registry[$"{path}\\{valueName}"] = RegistryRead.Dword(value);

        public void WriteRegistryBinary(RegistryHive hive, string path, string valueName, byte[] value) =>
            reader.Registry[$"{path}\\{valueName}"] = RegistryRead.Binary(value);

        public void DeleteRegistryValue(RegistryHive hive, string path, string valueName) =>
            reader.Registry.Remove($"{path}\\{valueName}");

        public void WriteSystemParameter(string action, bool value) => throw new NotSupportedException();
    }

    private sealed class FakeReader : ITuningStateReader
    {
        public Dictionary<string, RegistryRead> Registry { get; } = new(StringComparer.OrdinalIgnoreCase);
        public bool? DomainJoined { get; init; } = false;
        public bool? MdmEnrolled { get; init; } = false;
        public IReadOnlyList<StartupEntry>? StartupEntries { get; init; } = [];

        public RegistryRead ReadRegistryValue(RegistryHive hive, string path, string name) =>
            Registry.TryGetValue($"{path}\\{name}", out var read) ? read : RegistryRead.Absent;

        public bool? ReadSystemParameter(string action) => null;

        public OptionalFeatureState ReadOptionalFeature(string feature) => OptionalFeatureState.Disabled;

        public Guid? ReadActivePowerScheme() => null;

        public bool? IsDomainJoined() => DomainJoined;

        public bool? IsMdmEnrolled() => MdmEnrolled;

        public IReadOnlyList<StartupEntry>? ReadStartupEntries() => StartupEntries;
    }

    private sealed class ImmediateDispatcher : IUiDispatcher
    {
        public void Post(Action action) => action();
    }

    private sealed class KeyLocalizer : LocalizerBase
    {
        public override string Language => "en";

        public override string this[string key] => $"en:{key}";
    }
}
