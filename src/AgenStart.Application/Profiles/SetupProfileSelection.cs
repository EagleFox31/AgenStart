using AgenStart.Core.Catalogue;
using AgenStart.Core.Profiles;

namespace AgenStart.Application.Profiles;

/// <summary>
/// The one mapping between a usage-profile selection and the ids a setup profile stores (ADR-0003, LL-003).
/// Persisted ids come from the registry, never from <c>UserProfile.ToString()</c>.
/// </summary>
public static class SetupProfileSelection
{
    public static IReadOnlyList<string> ToIds(UserProfile selection, ProfileRegistry? registry = null) =>
        (registry ?? ProfileRegistry.Default).Expand(selection).Select(profile => profile.Id.Value).ToArray();

    /// <summary>
    /// Resolves registry ids or aliases, and also profile labels in any language so history entries
    /// recorded before ids were stored can still be exported. Every token must resolve.
    /// </summary>
    public static bool TryResolve(IEnumerable<string>? tokens, out UserProfile selection, ProfileRegistry? registry = null)
    {
        registry ??= ProfileRegistry.Default;
        selection = UserProfile.None;
        foreach (var token in tokens ?? [])
        {
            if (string.IsNullOrWhiteSpace(token))
            {
                continue;
            }

            var key = token.Trim();
            if (!registry.TryResolve(key, out var profile))
            {
                profile = registry.Profiles.FirstOrDefault(candidate =>
                    candidate.Label.Values.Values.Any(label => string.Equals(label, key, StringComparison.OrdinalIgnoreCase)))!;
            }

            // Planned profiles have no UserProfile flag yet: refuse rather than drop them silently.
            if (profile is null || !registry.Active.Contains(profile))
            {
                selection = UserProfile.None;
                return false;
            }

            selection |= registry.ToUserProfile(profile.Id);
        }

        return selection != UserProfile.None;
    }

    /// <summary>The ids stored in a validated document: v2 <c>profileIds</c>, or the v1 single <c>profileId</c>.</summary>
    public static IReadOnlyList<string> IdsOf(SetupProfileDocument document) =>
        document.ProfileIds is { Count: > 0 } ids ? ids : [document.ProfileId];
}
