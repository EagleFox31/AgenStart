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
    long? TotalMemoryMiB,
    bool SystemDriveIsHardDisk = false);

/// <summary>
/// The "modest machine" tier (design §4.1). Data that is unknown never makes a machine modest.
/// </summary>
public static class MachineTierCalculator
{
    private const double LowAvailableMemoryRatio = 0.15;
    private const int AddMemoryMaxMiB = 4096;

    public static MachineTierAssessment Assess(MachineSnapshot? snapshot, ModestTierThresholds thresholds)
    {
        ArgumentNullException.ThrowIfNull(thresholds);
        var systemDiskIsHdd = snapshot?.SystemDrive?.Media == StorageMediaKind.HardDisk;
        var totalMiB = snapshot?.Memory.TotalPhysicalBytes is { } total and > 0 ? (long)(total / (1024 * 1024)) : (long?)null;
        var processors = snapshot?.Cpu.LogicalProcessorCount is > 0 and var count ? count : (int?)null;

        var reasons = new List<MachineTierReason>();
        if (totalMiB <= thresholds.MaxRamMiB)
        {
            reasons.Add(MachineTierReason.LowMemory);
        }
        else if (systemDiskIsHdd && totalMiB <= thresholds.HddMaxRamMiB)
        {
            reasons.Add(MachineTierReason.HardDiskAndLimitedMemory);
        }

        if (processors <= thresholds.MaxLogicalProcessors)
        {
            reasons.Add(MachineTierReason.FewProcessors);
        }

        var advice = new List<HardwareAdvice>();
        if (systemDiskIsHdd)
        {
            advice.Add(HardwareAdvice.MoveToSsd);
        }

        if (totalMiB <= AddMemoryMaxMiB
            && snapshot?.Memory is { TotalPhysicalBytes: > 0 and var all, AvailablePhysicalBytes: { } available }
            && (double)available / all < LowAvailableMemoryRatio)
        {
            advice.Add(HardwareAdvice.AddMemory);
        }

        return new MachineTierAssessment(reasons.Count > 0 ? MachineTier.Modest : MachineTier.Standard, reasons, advice, totalMiB, systemDiskIsHdd);
    }
}
