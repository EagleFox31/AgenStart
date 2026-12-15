using AgenStart.Application.Profiles;
using AgenStart.Core.Catalogue;
using AgenStart.Core.Profiles;

namespace AgenStart.Application.Tests;

// LL-003: every active profile, alone or combined, must survive export -> file -> import.
public sealed class SetupProfileSelectionTests
{
    private readonly SetupProfileSerializer _serializer = new();

    public static TheoryData<string> ActiveProfileIds()
    {
        var data = new TheoryData<string>();
        foreach (var profile in ProfileRegistry.Default.Active)
        {
            data.Add(profile.Id.Value);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(ActiveProfileIds))]
    public void EveryActiveProfile_RoundTripsThroughTheFile(string id)
    {
        var flag = ProfileRegistry.Default.ToUserProfile(new ProfileId(id));

        Assert.Equal(flag, RoundTrip(flag));
    }

    [Fact]
    public void MultiProfileSelection_RoundTripsThroughTheFile()
    {
        var selection = UserProfile.Development | UserProfile.Gaming | UserProfile.Creative;

        Assert.Equal(["creative", "development", "gaming"], SetupProfileSelection.ToIds(selection).Order());
        Assert.Equal(selection, RoundTrip(selection));
    }

    [Fact]
    public void ExportedIds_ComeFromTheRegistryNotEnumNames()
    {
        Assert.Equal(["creative"], SetupProfileSelection.ToIds(UserProfile.Creative));
        Assert.Equal(["learning"], SetupProfileSelection.ToIds(UserProfile.Learning));
        Assert.Equal(["it-student"], SetupProfileSelection.ToIds(UserProfile.ItStudent));
    }

    [Theory]
    [InlineData("creation", UserProfile.Creative)]
    [InlineData("training", UserProfile.Learning)]
    [InlineData("personal", UserProfile.Personal)]
    public void V1Document_WithSingleLegacyProfileId_StillImports(string legacyId, UserProfile expected)
    {
        var json = $$"""
            {
              "kind": "{{SetupProfileDocument.CurrentKind}}",
              "schemaVersion": 1,
              "createdAtUtc": "2026-09-04T12:00:00+00:00",
              "profileId": "{{legacyId}}",
              "applications": [ { "applicationId": "7zip" } ]
            }
            """;

        var result = _serializer.Deserialize(json);

        Assert.True(result.IsValid);
        Assert.True(SetupProfileSelection.TryResolve(SetupProfileSelection.IdsOf(result.Profile!), out var selection));
        Assert.Equal(expected, selection);
    }

    [Fact]
    public void HistoryLabels_InEitherLanguage_ResolveForOlderEntries()
    {
        var labels = ProfileRegistry.Default.Expand(UserProfile.Business | UserProfile.Gaming)
            .Select(profile => profile.Label.En);

        Assert.True(SetupProfileSelection.TryResolve(labels, out var selection));
        Assert.Equal(UserProfile.Business | UserProfile.Gaming, selection);
    }

    [Theory]
    [InlineData("family")]
    [InlineData("not-a-profile")]
    public void UnknownOrPlannedProfile_IsRefused(string id)
    {
        Assert.False(SetupProfileSelection.TryResolve(["development", id], out var selection));
        Assert.Equal(UserProfile.None, selection);
    }

    private UserProfile RoundTrip(UserProfile selection)
    {
        var ids = SetupProfileSelection.ToIds(selection);
        var document = new SetupProfileDocument(
            SetupProfileDocument.CurrentKind,
            SetupProfileDocument.CurrentSchemaVersion,
            DateTimeOffset.UnixEpoch,
            ids[0],
            [new SetupProfileApplication("7zip")],
            null,
            ids);

        var result = _serializer.Deserialize(_serializer.Serialize(document));

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        Assert.True(SetupProfileSelection.TryResolve(SetupProfileSelection.IdsOf(result.Profile!), out var imported));
        return imported;
    }
}
