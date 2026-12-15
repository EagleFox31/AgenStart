using AgenStart.Core.Catalogue;

namespace AgenStart.Tuning;

/// <summary>Creates a system restore point before a machine batch; false when Windows refuses (protection off, policy).</summary>
public interface IRestorePoint
{
    bool TryCreate(string description);
}

/// <summary>Exit codes of the elevated helper, read by the app that launched it.</summary>
public enum ElevatedTuningExit
{
    Done = 0,
    SomeFailed = 1,
    Refused = 2,
    NoRestorePoint = 3,

    /// <summary>Restore only: a setting changed since AgenStart applied it and was left as is.</summary>
    Drifted = 4
}

/// <summary>
/// The elevated helper is the app itself relaunched with this verb. It receives only an action and setting ids,
/// reloads the packaged catalogue and safety floor, and revalidates everything: the caller is not trusted.
/// </summary>
public static class ElevatedTuning
{
    public const string Verb = "--tuning-elevated";
    public const string Apply = "apply";
    public const string Restore = "restore";
    public const string WithoutRestorePoint = "--without-restore-point";
    public const string OverwriteDrift = "--overwrite-drift";

    public static IReadOnlyList<string> Arguments(string action, IEnumerable<string> settingIds, bool withoutRestorePoint = false, bool overwriteDrift = false) =>
        [Verb, action, .. settingIds, .. withoutRestorePoint ? new[] { WithoutRestorePoint } : [], .. overwriteDrift ? new[] { OverwriteDrift } : []];

    /// <summary>Runs one batch. Nothing is written unless every id is a known, machine-writable setting.</summary>
    public static ElevatedTuningExit Run(IReadOnlyList<string> arguments, TuningCatalogue catalogue, TuningApplier machineApplier, IRestorePoint restorePoint)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(catalogue);
        ArgumentNullException.ThrowIfNull(machineApplier);
        ArgumentNullException.ThrowIfNull(restorePoint);

        if (arguments.Count < 3 || arguments[0] != Verb || arguments[1] is not (Apply or Restore))
        {
            return ElevatedTuningExit.Refused;
        }

        var action = arguments[1];
        var rest = arguments.Skip(2).ToArray();
        var withoutRestorePoint = rest.Contains(WithoutRestorePoint, StringComparer.Ordinal);
        var overwriteDrift = rest.Contains(OverwriteDrift, StringComparer.Ordinal);
        var ids = rest.Where(argument => argument is not (WithoutRestorePoint or OverwriteDrift)).ToArray();
        var settings = ids.Select(id => catalogue.Settings.FirstOrDefault(setting => setting.Id == id) ?? StartupTuning.FromId(id)).ToArray();
        if (ids.Length == 0 || ids.Distinct(StringComparer.Ordinal).Count() != ids.Length
            || settings.Any(setting => setting is null || !TuningApplier.IsMachineWritable(setting))
            || overwriteDrift && action != Restore)
        {
            return ElevatedTuningExit.Refused;
        }

        if (action == Restore)
        {
            var outcomes = settings.Select(setting => machineApplier.Restore(setting!, overwriteDrift).Outcome).ToArray();
            return outcomes.All(outcome => outcome is TuningActionOutcome.Restored or TuningActionOutcome.NothingToRestore) ? ElevatedTuningExit.Done
                : outcomes.All(outcome => outcome is TuningActionOutcome.Restored or TuningActionOutcome.NothingToRestore or TuningActionOutcome.Drifted) ? ElevatedTuningExit.Drifted
                : ElevatedTuningExit.SomeFailed;
        }

        // Design §7.4: no silent bypass. Without a point the user decides, then the app relaunches with the flag.
        if (!withoutRestorePoint && !restorePoint.TryCreate("AgenStart: Windows settings"))
        {
            return ElevatedTuningExit.NoRestorePoint;
        }

        // Every setting is attempted: one failure must not leave the rest of the batch silently undone.
        var applied = settings.Select(setting => machineApplier.Apply(setting!).Outcome).ToArray();
        return applied.All(outcome => outcome is TuningActionOutcome.Applied or TuningActionOutcome.AlreadySet)
            ? ElevatedTuningExit.Done
            : ElevatedTuningExit.SomeFailed;
    }

    /// <summary>
    /// Design §6.3: low-risk essential and recommended settings are pre-checked, and so are the modest tier's
    /// fluidity settings; medium and high risk never are.
    /// </summary>
    public static bool IsPreselected(TuningRow row, MachineTier tier)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row.Status == TuningStatus.Differs
            && row.Setting.Risk == TuningRisk.Low
            && (row.Level is RecommendationLevel.Essential or RecommendationLevel.Recommended
                || tier == MachineTier.Modest && row.RecommendedForTier);
    }
}
