using AgenStart.Tuning;

namespace AgenStart.Desktop.LocalData;

/// <summary>The Windows tuning catalogue shipped with the app, read like the catalogue: file next to the app, else embedded.</summary>
internal static class PackagedWindowsTuning
{
    private const string ResourceName = "AgenStart.Data.windows-tuning.json";

    public static TuningCatalogue Load()
    {
        var externalPath = Path.Combine(AppContext.BaseDirectory, "Data", "windows-tuning.json");
        using var stream = File.Exists(externalPath)
            ? File.OpenRead(externalPath)
            : typeof(PackagedWindowsTuning).Assembly.GetManifestResourceStream(ResourceName)
                ?? throw new InvalidDataException(
                    $"The Windows tuning catalogue is unavailable. Expected '{externalPath}' or embedded resource '{ResourceName}'.");
        return new TuningCatalogueLoader().Load(stream);
    }
}
