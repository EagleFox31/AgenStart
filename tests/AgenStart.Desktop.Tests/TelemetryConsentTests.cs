using System.Text.Json;
using System.Text.Json.Nodes;
using AgenStart.Core.Machine;
using AgenStart.Desktop.LocalData;
using AgenStart.Telemetry;

namespace AgenStart.Desktop.Tests;

public sealed class TelemetryConsentTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "agenstart-tests-" + Guid.NewGuid().ToString("N"));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public async Task Without_opt_in_nothing_is_queued_or_sent()
    {
        var (viewModel, sender, _) = await CreateAsync();

        viewModel.ReportMachine(Snapshot(), "Dell Inc.", TelemetryFormFactor.Laptop);
        await viewModel.FlushTelemetryAtExitAsync();

        Assert.False(viewModel.TelemetryEnabled);
        Assert.Empty(sender.Payloads);
        Assert.Empty(sender.Deleted);
        viewModel.ShowTelemetryPreview();
        Assert.False(viewModel.TelemetryPreview!.TrimStart().StartsWith('{'));
    }

    [Fact]
    public async Task Opting_in_creates_and_saves_an_id_and_registers_the_machine_once()
    {
        var (viewModel, sender, store) = await CreateAsync();

        viewModel.TelemetryEnabled = true;
        var id = await WaitForSavedIdAsync(store, expectNull: false);
        viewModel.ReportMachine(Snapshot(), "Dell Inc.", TelemetryFormFactor.Laptop);
        viewModel.ReportMachine(Snapshot(), "Dell Inc.", TelemetryFormFactor.Laptop);
        await viewModel.FlushTelemetryAtExitAsync();

        var payload = Assert.Single(sender.Payloads);
        var body = JsonNode.Parse(payload)!;
        Assert.Equal(id.ToString("D"), (string?)body["installationId"]);
        Assert.Equal("installation_registered", (string?)body["events"]![0]!["name"]);
    }

    [Fact]
    public async Task Opting_out_forgets_the_id_drops_the_queue_and_asks_the_server_to_delete_it()
    {
        var (viewModel, sender, store) = await CreateAsync();
        sender.Accept = false;
        viewModel.TelemetryEnabled = true;
        var id = await WaitForSavedIdAsync(store, expectNull: false);
        viewModel.ReportMachine(Snapshot(), null, TelemetryFormFactor.Desktop);

        viewModel.TelemetryEnabled = false;
        await WaitForSavedIdAsync(store, expectNull: true);
        sender.Payloads.Clear();
        await viewModel.FlushTelemetryAtExitAsync();

        Assert.False(viewModel.TelemetryEnabled);
        Assert.Equal([id], sender.Deleted);
        Assert.Empty(sender.Payloads);

        // Opting in again starts a new identity.
        viewModel.TelemetryEnabled = true;
        Assert.NotEqual(id, await WaitForSavedIdAsync(store, expectNull: false));
    }

    [Fact]
    public async Task Clearing_local_data_resets_the_id()
    {
        var (viewModel, sender, store) = await CreateAsync();
        viewModel.TelemetryEnabled = true;
        var id = await WaitForSavedIdAsync(store, expectNull: false);

        await viewModel.ConfirmClearLocalDataAsync(Ct);

        Assert.False(viewModel.TelemetryEnabled);
        Assert.Null((await store.LoadSettingsAsync(Ct)).TelemetryInstallationId);
        Assert.Equal([id], sender.Deleted);
    }

    [Fact]
    public async Task A_saved_id_turns_telemetry_on_at_startup()
    {
        var id = Guid.NewGuid();
        var store = new LocalExperienceStore(_directory);
        await store.SaveSettingsAsync(new DesktopSettings(TelemetryInstallationId: id), Ct);
        var (viewModel, sender, _) = await CreateAsync(store);

        Assert.True(viewModel.TelemetryEnabled);
        viewModel.ReportMachine(Snapshot(), null, TelemetryFormFactor.Desktop);
        await viewModel.FlushTelemetryAtExitAsync();

        // Registration is sent once per opt-in, not at every launch.
        Assert.Empty(sender.Payloads);
    }

    [Fact]
    public async Task The_preview_is_exactly_the_next_payload()
    {
        var (viewModel, sender, store) = await CreateAsync();
        sender.Accept = false; // the first attempt fails, so the batch stays queued for its one retry
        viewModel.TelemetryEnabled = true;
        await WaitForSavedIdAsync(store, expectNull: false);
        viewModel.ReportMachine(Snapshot(), "LENOVO", TelemetryFormFactor.Laptop);

        viewModel.ShowTelemetryPreview();
        var preview = viewModel.TelemetryPreview!;
        sender.Accept = true;
        sender.Payloads.Clear();
        await viewModel.FlushTelemetryAtExitAsync();

        Assert.Contains(Environment.NewLine, preview, StringComparison.Ordinal);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(preview), JsonNode.Parse(Assert.Single(sender.Payloads))));
    }

    private async Task<(LocalExperienceViewModel ViewModel, FakeSender Sender, LocalExperienceStore Store)> CreateAsync(
        LocalExperienceStore? store = null)
    {
        store ??= new LocalExperienceStore(_directory);
        var sender = new FakeSender();
        var viewModel = new LocalExperienceViewModel(store, telemetry: new TelemetryClient(sender));
        await viewModel.InitializeAsync(Ct);
        return (viewModel, sender, store);
    }

    // Settings are saved in the background, as in the app.
    private static async Task<Guid> WaitForSavedIdAsync(LocalExperienceStore store, bool expectNull)
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            Guid? id = null;
            try
            {
                id = (await store.LoadSettingsAsync(Ct)).TelemetryInstallationId;
            }
            catch (IOException)
            {
            }

            if (expectNull ? id is null : id is not null)
            {
                return id ?? Guid.Empty;
            }

            await Task.Delay(20, Ct);
        }

        throw new TimeoutException("settings were not saved");
    }

    private static MachineSnapshot Snapshot() =>
        new(
            new PlatformSnapshot(PlatformKind.Windows, "Windows 11 Pro", "24H2", new Version(10, 0, 26100), "26100", "1", MachineArchitecture.X64, MachineArchitecture.X64),
            new CpuSnapshot("CPU", MachineArchitecture.X64, 8),
            new MemorySnapshot(16UL << 30, 8UL << 30),
            [new GpuSnapshot("Intel(R) UHD Graphics", "Intel Corporation")],
            [new StorageSnapshot(@"C:\", StorageKind.Fixed, 512L << 30, 100L << 30, true, StorageMediaKind.SolidState)],
            new PackageManagerSnapshot(PackageManagerKind.WinGet, CapabilityState.Available, new Version(1, 9)),
            new CapabilitySnapshot(GpuCapabilityState.Available),
            [],
            DateTimeOffset.UnixEpoch);

    private sealed class FakeSender : ITelemetrySender
    {
        public bool Accept { get; set; } = true;
        public List<string> Payloads { get; } = [];
        public List<Guid> Deleted { get; } = [];

        public Task<bool> SendAsync(string payload, CancellationToken cancellationToken)
        {
            Payloads.Add(payload);
            return Task.FromResult(Accept);
        }

        public Task DeleteInstallationAsync(Guid installationId, CancellationToken cancellationToken)
        {
            Deleted.Add(installationId);
            return Task.CompletedTask;
        }
    }
}
