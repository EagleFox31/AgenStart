using AgenStart.Core.Catalogue;

namespace AgenStart.Tuning.Tests;

/// <summary>Group Policy values written by the elevated helper: AgenStart owns only what its machine journal records.</summary>
public sealed class PolicyTuningTests : IDisposable
{
    private const string PolicyPath = @"SOFTWARE\Policies\Microsoft\Windows\Example";
    private const string PolicyKey = PolicyPath + @"\Flag";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "agenstart-tuning-tests", Guid.NewGuid().ToString("N"));
    private readonly FakeTuningReader _reader = new();
    private readonly FakeMachineWriter _writer;
    private readonly FileTuningJournalStore _journal;
    private readonly TuningApplier _machine;

    public PolicyTuningTests()
    {
        _writer = new FakeMachineWriter(_reader);
        _journal = new FileTuningJournalStore(_directory);
        _machine = new TuningApplier(_reader, _writer, _journal, TuningScope.Machine);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private static TuningSetting Policy(string id = "policy.example", RegistryHive hive = RegistryHive.LocalMachine, string path = PolicyPath) =>
        new(id, "t", "e", TuningRisk.Low, TuningRestart.None, [], [], new TuningApplicability(null, false),
            [new TuningTarget(TuningMechanism.PolicyValue, new TuningSource(TuningSourceKind.PolicyDocumented, "https://learn.microsoft.com/x", []), "1", hive, path, "Flag")]);

    private static TuningJournalEntry Owned(string id = "policy.example", string path = PolicyPath, string applied = "1") =>
        new(id, "registry-value", "HKLM", path, "Flag", null, null, applied);

    [Fact]
    public void Evaluator_treats_a_policy_as_its_own_only_when_the_journal_matches_id_path_and_value()
    {
        _reader.Registry[PolicyKey] = RegistryRead.Dword(1);

        Assert.Equal(TuningStatus.AlreadySet, TuningEvaluator.Status(Policy(), _reader, [Owned()]));
        Assert.Equal(TuningStatus.ManagedByOrganization, TuningEvaluator.Status(Policy(), _reader));
        Assert.Equal(TuningStatus.ManagedByOrganization, TuningEvaluator.Status(Policy(), _reader, []));
        Assert.Equal(TuningStatus.ManagedByOrganization, TuningEvaluator.Status(Policy(), _reader, [Owned(id: "policy.other")]));
        Assert.Equal(TuningStatus.ManagedByOrganization, TuningEvaluator.Status(Policy(), _reader, [Owned(path: @"SOFTWARE\Policies\Other")]));
        Assert.Equal(TuningStatus.ManagedByOrganization, TuningEvaluator.Status(Policy(), _reader, [Owned(applied: "0")]));
    }

    [Fact]
    public void Machine_scope_writes_an_absent_policy_journals_it_and_restore_deletes_it()
    {
        var setting = Policy();

        Assert.Equal(TuningActionOutcome.Applied, _machine.Apply(setting).Outcome);
        Assert.Equal(RegistryRead.Dword(1), _reader.Registry[PolicyKey]);
        var entry = Assert.Single(_journal.Load().Entries);
        Assert.Equal(("registry-value", "HKLM", null), (entry.Mechanism, entry.Hive, entry.Original));

        var writes = _writer.Writes;
        Assert.Equal(TuningActionOutcome.AlreadySet, _machine.Apply(setting).Outcome);
        Assert.Equal(writes, _writer.Writes);

        Assert.Equal(TuningActionOutcome.Restored, _machine.Restore(setting).Outcome);
        Assert.False(_reader.Registry.ContainsKey(PolicyKey));
        Assert.Empty(_journal.Load().Entries);
    }

    [Fact]
    public void A_foreign_policy_is_left_alone()
    {
        _reader.Registry[PolicyKey] = RegistryRead.Dword(0);

        Assert.Equal(TuningActionOutcome.Managed, _machine.Apply(Policy()).Outcome);
        Assert.Equal(0, _writer.Writes);
        Assert.Equal(RegistryRead.Dword(0), _reader.Registry[PolicyKey]);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void A_managed_machine_gets_no_policy_write(bool domain, bool mdm)
    {
        _reader.DomainJoined = domain;
        _reader.MdmEnrolled = mdm;

        Assert.Equal(TuningActionOutcome.Managed, _machine.Apply(Policy()).Outcome);
        Assert.Equal(0, _writer.Writes);
    }

    [Fact]
    public void Only_machine_policies_are_writable_and_only_by_the_elevated_helper()
    {
        Assert.True(TuningApplier.IsMachineWritable(Policy()));
        Assert.False(TuningApplier.IsMachineWritable(Policy(hive: RegistryHive.CurrentUser, path: @"Software\Policies\Example")));
        Assert.False(TuningApplier.IsWritable(Policy()));
        Assert.False(TuningApplier.IsWritable(Policy(hive: RegistryHive.CurrentUser, path: @"Software\Policies\Example")));
    }
}
