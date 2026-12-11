using AgenStart.Core.Machine;

namespace AgenStart.Tuning;

public enum MachineTierReason
{
    LowMemory,
    HardDiskAndLimitedMemory,
    FewProcessors
}

public enum HardwareAdvice
{
    MoveToSsd,
    AddMemory
}

public sealed record MachineTierAssessment(
    MachineTier Tier,
    IReadOnlyList<MachineTierReason> Reasons,
    IReadOnlyList<HardwareAdvice> Advice,
    long? TotalMemoryMiB);

/// <summary>
/// The "modest machine" tier (design §4.1). Data that is unknown never makes a machine modest.
/// </summary>
public static class MachineTierCalculator
{
    private const double LowAvailableMemoryRatio = 0.15;
    private const int AddMemoryMaxMiB = 4096;

    /// <param name="systemDiskIsHdd">
    /// <c>null</c> when the media kind of the system disk is unknown.
    /// shortcut: the inventory has no media kind yet, so callers pass null and the HDD rule and SSD
    /// advice stay off; wire it once MachineSnapshot reports the system disk's media kind (design §4.2).
    /// </param>
    public static MachineTierAssessment Assess(MachineSnapshot? snapshot, ModestTierThresholds thresholds, bool? systemDiskIsHdd = null)
    {
        ArgumentNullException.ThrowIfNull(thresholds);
        var totalMiB = snapshot?.Memory.TotalPhysicalBytes is { } total and > 0 ? (long)(total / (1024 * 1024)) : (long?)null;
        var processors = snapshot?.Cpu.LogicalProcessorCount is > 0 and var count ? count : (int?)null;

        var reasons = new List<MachineTierReason>();
        if (totalMiB <= thresholds.MaxRamMiB)
        {
            reasons.Add(MachineTierReason.LowMemory);
        }
        else if (systemDiskIsHdd == true && totalMiB <= thresholds.HddMaxRamMiB)
        {
            reasons.Add(MachineTierReason.HardDiskAndLimitedMemory);
        }

        if (processors <= thresholds.MaxLogicalProcessors)
        {
            reasons.Add(MachineTierReason.FewProcessors);
        }

        var advice = new List<HardwareAdvice>();
        if (systemDiskIsHdd == true)
        {
            advice.Add(HardwareAdvice.MoveToSsd);
        }

        if (totalMiB <= AddMemoryMaxMiB
            && snapshot?.Memory is { TotalPhysicalBytes: > 0 and var all, AvailablePhysicalBytes: { } available }
            && (double)available / all < LowAvailableMemoryRatio)
        {
            advice.Add(HardwareAdvice.AddMemory);
        }

        return new MachineTierAssessment(reasons.Count > 0 ? MachineTier.Modest : MachineTier.Standard, reasons, advice, totalMiB);
    }
}
