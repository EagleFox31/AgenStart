using Xunit;
using System.Net;
using System.Text.Json.Nodes;
using AgenStart.Telemetry;

namespace AgenStart.Telemetry.Tests;

public sealed class TelemetryClientTests
{
    private static readonly Guid InstallationId = Guid.Parse("3f0c1f9e-8a51-4a0c-9a1e-0c2b7d1e6a44");
    private static readonly DateOnly Day = new(2026, 12, 15);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly TelemetryHeader Header =
        new("0.5.0", TelemetryPlatform.Windows, TelemetryOsFamily.Windows11, TelemetryArchitecture.X64);

    [Fact]
    public async Task Nothing_is_queued_or_sent_without_opt_in()
    {
        var sender = new FakeSender();
        var client = Create(sender, enabled: false);

        client.Enqueue(Completed());

        Assert.Equal(0, client.QueuedCount);
        Assert.Null(client.PreviewNextBatch());
        Assert.False(await client.FlushAsync(true, Ct));
        Assert.Empty(sender.Payloads);
    }

    [Fact]
    public async Task Preview_matches_the_payload_sent()
    {
        var sender = new FakeSender();
        var client = Create(sender);
        client.Enqueue(Completed());
        client.Enqueue(new ProfileSelectedEvent(Day, "developer"));

        var preview = client.PreviewNextBatch();
        Assert.True(await client.FlushAsync(cancellationToken: Ct));

        Assert.NotNull(preview);
        Assert.Contains("\n", preview, StringComparison.Ordinal);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(preview), JsonNode.Parse(Assert.Single(sender.Payloads))));
        Assert.Equal(0, client.QueuedCount);
    }

    [Fact]
    public async Task Opt_out_discards_the_queue_and_asks_the_server_to_delete_the_id()
    {
        var sender = new FakeSender();
        var client = Create(sender);
        client.Enqueue(Completed());

        await client.DisableAsync(InstallationId, Ct);
        client.Enqueue(Completed());

        Assert.False(client.IsEnabled);
        Assert.Equal(0, client.QueuedCount);
        Assert.Equal([InstallationId], sender.Deleted);
        Assert.False(await client.FlushAsync(true, Ct));
        Assert.Empty(sender.Payloads);
    }

    [Fact]
    public void Queue_keeps_the_newest_events_up_to_the_cap()
    {
        var client = Create(new FakeSender());
        for (var index = 0; index < TelemetryClient.QueueCapacity + 5; index++)
        {
            client.Enqueue(new SetupCompletedEvent(Day, "developer", index, 0));
        }

        Assert.Equal(TelemetryClient.QueueCapacity, client.QueuedCount);
        var first = JsonNode.Parse(client.PreviewNextBatch()!)!["events"]![0]!;
        Assert.Equal(5, first["appsSucceeded"]!.GetValue<int>());
    }

    [Fact]
    public async Task Flush_runs_at_most_once_an_hour_unless_forced()
    {
        var sender = new FakeSender();
        var time = new ManualTime();
        var client = Create(sender, time: time);
        client.Enqueue(Completed());
        Assert.True(await client.FlushAsync(cancellationToken: Ct));

        client.Enqueue(Completed());
        Assert.False(await client.FlushAsync(cancellationToken: Ct));
        time.Advance(TelemetryClient.FlushInterval);
        Assert.True(await client.FlushAsync(cancellationToken: Ct));

        client.Enqueue(Completed());
        Assert.True(await client.FlushAsync(true, Ct));
        Assert.Equal(3, sender.Payloads.Count);
    }

    [Fact]
    public async Task A_failed_batch_is_retried_once_then_dropped()
    {
        var sender = new FakeSender { Accept = false };
        var client = Create(sender);
        client.Enqueue(Completed());

        Assert.False(await client.FlushAsync(true, Ct));
        Assert.Equal(1, client.QueuedCount);
        Assert.False(await client.FlushAsync(true, Ct));
        Assert.Equal(0, client.QueuedCount);
        Assert.Equal(2, sender.Payloads.Count);
    }

    [Fact]
    public async Task A_network_error_counts_as_a_failed_attempt()
    {
        var sender = new FakeSender { Throw = true };
        var client = Create(sender);
        client.Enqueue(Completed());

        Assert.False(await client.FlushAsync(true, Ct));
        Assert.Equal(1, client.QueuedCount);
    }

    [Fact]
    public async Task Without_an_endpoint_nothing_is_sent_but_the_preview_still_works()
    {
        var client = new TelemetryClient(sender: null);
        client.SetHeader(Header);
        client.Enable(InstallationId);
        client.Enqueue(Completed());

        Assert.NotNull(client.PreviewNextBatch());
        Assert.False(await client.FlushAsync(true, Ct));
        await client.DisableAsync(InstallationId, Ct);
    }

    [Fact]
    public async Task Http_sender_posts_events_and_deletes_the_installation_under_the_base_path()
    {
        var handler = new RecordingHandler();
        using var sender = new HttpTelemetrySender(new Uri("https://telemetry.example.test/api"), handler);

        Assert.True(await sender.SendAsync("{}", Ct));
        await sender.DeleteInstallationAsync(InstallationId, Ct);

        Assert.Equal(
            [$"POST https://telemetry.example.test/api/v1/events", $"DELETE https://telemetry.example.test/api/v1/installations/{InstallationId:D}"],
            handler.Requests);
    }

    [Theory]
    [InlineData("https://telemetry.example.test", true)]
    [InlineData("http://localhost:8080", true)]
    [InlineData("http://telemetry.example.test", false)]
    [InlineData("ftp://telemetry.example.test", false)]
    public void Only_https_or_loopback_http_endpoints_are_allowed(string endpoint, bool allowed)
    {
        Assert.Equal(allowed, HttpTelemetrySender.IsAllowedEndpoint(new Uri(endpoint)));
    }

    [Theory]
    [InlineData(2, "LENOVO", "20XW", TelemetryFormFactor.Laptop)]
    [InlineData(8, "Microsoft Corporation", "Surface Pro", TelemetryFormFactor.Laptop)]
    [InlineData(1, "Dell Inc.", "OptiPlex 7090", TelemetryFormFactor.Desktop)]
    [InlineData(1, "Microsoft Corporation", "Virtual Machine", TelemetryFormFactor.Virtual)]
    [InlineData(null, "innotek GmbH", "VirtualBox", TelemetryFormFactor.Virtual)]
    [InlineData(null, null, null, TelemetryFormFactor.Unknown)]
    public void Form_factor_comes_from_the_chassis_type_and_hypervisor_names(
        int? pcSystemType, string? manufacturer, string? model, TelemetryFormFactor expected)
    {
        Assert.Equal(expected, TelemetryDeviceMapper.MapFormFactor(pcSystemType, manufacturer, model));
    }

    private static TelemetryClient Create(ITelemetrySender sender, bool enabled = true, TimeProvider? time = null)
    {
        var client = new TelemetryClient(sender, time ?? new ManualTime());
        client.SetHeader(Header);
        if (enabled)
        {
            client.Enable(InstallationId);
        }

        return client;
    }

    private static SetupCompletedEvent Completed() => new(Day, "developer", 3, 1);

    private sealed class FakeSender : ITelemetrySender
    {
        public bool Accept { get; set; } = true;
        public bool Throw { get; set; }
        public List<string> Payloads { get; } = [];
        public List<Guid> Deleted { get; } = [];

        public Task<bool> SendAsync(string payload, CancellationToken cancellationToken)
        {
            Payloads.Add(payload);
            return Throw ? throw new HttpRequestException("offline") : Task.FromResult(Accept);
        }

        public Task DeleteInstallationAsync(Guid installationId, CancellationToken cancellationToken)
        {
            Deleted.Add(installationId);
            return Task.CompletedTask;
        }
    }

    private sealed class ManualTime : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 15, 9, 0, 0, TimeSpan.Zero);

        public void Advance(TimeSpan by) => _now += by;

        public override DateTimeOffset GetUtcNow() => _now;
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add($"{request.Method} {request.RequestUri}");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Accepted));
        }
    }
}
