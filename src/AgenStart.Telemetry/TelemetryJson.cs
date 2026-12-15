using System.Text.Json;
using System.Text.Json.Serialization;

namespace AgenStart.Telemetry;

// Lists the DTOs only: any other type (a MachineSnapshot, for instance) has no metadata here,
// so it cannot be written through the telemetry path.
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.Never)]
[JsonSerializable(typeof(TelemetryEnvelope))]
public sealed partial class TelemetryJsonContext : JsonSerializerContext;

public static class TelemetryJson
{
    public static string Serialize(TelemetryEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        if (envelope.Events.Count is 0 or > TelemetryEnvelope.MaxEvents)
        {
            throw new ArgumentException(
                $"A telemetry batch holds 1 to {TelemetryEnvelope.MaxEvents} events; got {envelope.Events.Count}.",
                nameof(envelope));
        }

        return JsonSerializer.Serialize(envelope, TelemetryJsonContext.Default.TelemetryEnvelope);
    }
}
