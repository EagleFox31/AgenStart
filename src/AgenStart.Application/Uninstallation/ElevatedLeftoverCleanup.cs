using System.Text.Json;
using System.Text.RegularExpressions;
using AgenStart.Uninstall;

namespace AgenStart.Application.Uninstallation;

/// <summary>Exit codes of the elevated leftover helper, read by the app that launched it.</summary>
public enum ElevatedLeftoverExit
{
    Done = 0,
    SomeFailed = 1,
    Refused = 2,
    StillInstalled = 3
}

/// <summary>What the non-elevated app asks the helper to remove: ids and reviewed fingerprints, never targets.</summary>
public sealed record MachineLeftoverRequest(
    string SessionId,
    InstalledProgram Program,
    IReadOnlyDictionary<string, string> Fingerprints,
    bool IncludeUserData,
    bool AcceptLargeVolume);

/// <summary>Strict two-way mapping of the request file (LL-003: explicit enum tokens, unknown values refused).</summary>
public static partial class MachineLeftoverRequestJson
{
    public const int MaxBytes = 256 * 1024;
    public const int MaxItems = 500;

    public static string Write(MachineLeftoverRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var program = request.Program;
        return JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["sessionId"] = request.SessionId,
            ["includeUserData"] = request.IncludeUserData,
            ["acceptLargeVolume"] = request.AcceptLargeVolume,
            ["items"] = request.Fingerprints.Select(pair => new Dictionary<string, string> { ["id"] = pair.Key, ["fingerprint"] = pair.Value }).ToArray(),
            ["program"] = new Dictionary<string, string?>
            {
                ["id"] = program.Id,
                ["displayName"] = program.DisplayName,
                ["publisher"] = program.Publisher,
                ["version"] = program.Version,
                ["scope"] = program.Scope == ProgramScope.Machine ? "machine" : "user",
                ["source"] = InstalledProgramId.SourceToken(program.Source),
                ["registryKeyPath"] = program.RegistryKeyPath,
                ["installLocation"] = program.InstallLocation,
                ["msiProductCode"] = program.MsiProductCode,
                ["winGetPackageId"] = program.WinGetPackageId
            }
        });
    }

    /// <summary>Null for anything malformed, oversized or out of shape: the helper then refuses the whole request.</summary>
    public static MachineLeftoverRequest? TryRead(string? json)
    {
        if (string.IsNullOrEmpty(json) || json.Length > MaxBytes)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var sessionId = root.GetProperty("sessionId").GetString();
            var items = root.GetProperty("items");
            if (sessionId is null || !SessionIdPattern().IsMatch(sessionId) || items.GetArrayLength() is 0 or > MaxItems)
            {
                return null;
            }

            var fingerprints = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var item in items.EnumerateArray())
            {
                var id = item.GetProperty("id").GetString();
                var fingerprint = item.GetProperty("fingerprint").GetString();
                if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(fingerprint) || !fingerprints.TryAdd(id, fingerprint))
                {
                    return null;
                }
            }

            var program = root.GetProperty("program");
            string? Text(string name) => program.TryGetProperty(name, out var value) ? value.GetString() : null;
            ProgramSource? source = Text("source") switch
            {
                "registry" => ProgramSource.Registry,
                "winget" => ProgramSource.WinGet,
                "msix" => ProgramSource.Msix,
                _ => null
            };
            ProgramScope? scope = Text("scope") switch
            {
                "machine" => ProgramScope.Machine,
                "user" => ProgramScope.User,
                _ => null
            };
            if (Text("id") is not { Length: > 0 } programId || Text("displayName") is not { } displayName || source is null || scope is null)
            {
                return null;
            }

            return new MachineLeftoverRequest(
                sessionId,
                new InstalledProgram
                {
                    Id = programId,
                    DisplayName = displayName,
                    Publisher = Text("publisher"),
                    Version = Text("version"),
                    Scope = scope.Value,
                    Source = source.Value,
                    RegistryKeyPath = Text("registryKeyPath"),
                    InstallLocation = Text("installLocation"),
                    MsiProductCode = Text("msiProductCode"),
                    WinGetPackageId = Text("winGetPackageId")
                },
                fingerprints,
                root.GetProperty("includeUserData").GetBoolean(),
                root.GetProperty("acceptLargeVolume").GetBoolean());
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }

    [GeneratedRegex("^uninstall-[0-9]{8}T[0-9]{6}Z-[0-9a-f]{8}$", RegexOptions.CultureInvariant)]
    internal static partial Regex SessionIdPattern();
}

/// <summary>
/// The elevated helper for machine-scope leftovers (design P5a) is the app itself relaunched with this verb
/// and one argument, the request file. The caller is not trusted: targets and kinds come from the helper's
/// own fresh plan, matched only by id and reviewed fingerprint, and <see cref="LeftoverScopeMode.Machine"/>
/// refuses every user-scope item.
/// </summary>
public static class ElevatedLeftoverCleanup
{
    public const string Verb = "--uninstall-elevated";

    public static IReadOnlyList<string> Arguments(string requestPath) => [Verb, requestPath];

    /// <summary>True when <paramref name="path"/> is <c>…\AgenStart\uninstall\requests\&lt;sessionId&gt;.json</c>.</summary>
    public static bool IsRequestPath(string path, string sessionId) =>
        !string.IsNullOrEmpty(path)
        && Path.IsPathFullyQualified(path)
        && !path.Contains("..", StringComparison.Ordinal)
        && path.EndsWith(Path.DirectorySeparatorChar + Path.Combine("AgenStart", "uninstall", "requests", sessionId + ".json"), StringComparison.OrdinalIgnoreCase);

    public static async Task<ElevatedLeftoverExit> RunAsync(
        IReadOnlyList<string> arguments,
        Func<string, string?> readRequest,
        Func<string, bool> journalExists,
        IUninstallPlanSource planSource,
        IReadOnlyList<InstalledProgram> inventory,
        Func<MachineLeftoverRequest, LeftoverCleanupSession> createSession,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(readRequest);
        ArgumentNullException.ThrowIfNull(journalExists);
        ArgumentNullException.ThrowIfNull(planSource);
        ArgumentNullException.ThrowIfNull(inventory);
        ArgumentNullException.ThrowIfNull(createSession);

        if (arguments.Count != 2 || arguments[0] != Verb)
        {
            return ElevatedLeftoverExit.Refused;
        }

        var request = MachineLeftoverRequestJson.TryRead(readRequest(arguments[1]));
        // One request, one run: an existing journal means this session already ran.
        if (request is null || !IsRequestPath(arguments[1], request.SessionId) || journalExists(request.SessionId))
        {
            return ElevatedLeftoverExit.Refused;
        }

        var fresh = await planSource.CreatePlanAsync(request.Program, inventory, cancellationToken).ConfigureAwait(false);
        PlanItem[] Reviewed(IEnumerable<PlanItem> items) => items
            .Where(item => request.Fingerprints.ContainsKey(item.ItemId))
            .Select(item => item with { Fingerprint = request.Fingerprints[item.ItemId] })
            .ToArray();
        var reviewed = fresh with { Leftovers = Reviewed(fresh.Leftovers), ProtectedUserData = Reviewed(fresh.ProtectedUserData) };

        var report = await createSession(request).RunAsync(
            new LeftoverCleanupRequest(
                request.Program,
                inventory,
                reviewed,
                request.Fingerprints.Keys.ToHashSet(StringComparer.Ordinal),
                // The person confirmed in the app, then approved the UAC prompt for exactly this request.
                new LeftoverCleanupConsent(true, request.IncludeUserData, request.AcceptLargeVolume)),
            cancellationToken).ConfigureAwait(false);

        return report.DiagnosticCode is LeftoverCleanupSession.StillInstalled or LeftoverCleanupSession.InventoryUnavailable ? ElevatedLeftoverExit.StillInstalled
            : report.Items.All(item => item.Outcome is UninstallOutcome.Recycled or UninstallOutcome.ExportedAndRemoved or UninstallOutcome.NoOp) ? ElevatedLeftoverExit.Done
            : ElevatedLeftoverExit.SomeFailed;
    }
}
