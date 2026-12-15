namespace AgenStart.Tuning;

/// <summary>
/// Hard-coded safety floor (design §7.2). The catalogue cannot lift it: a target touching Defender,
/// Windows Update, SmartScreen, the firewall, UAC, BitLocker, VBS/HVCI, CPU mitigations, the page
/// file, WinRE or the restore-point frequency makes the whole catalogue invalid.
/// </summary>
public static class TuningSafetyFloor
{
    // Matched case-insensitively against "<path>\<value name>".
    private static readonly (string Fragment, string Area)[] RegistryFragments =
    [
        (@"\Windows Defender", "Defender"),
        (@"\Microsoft Antimalware", "Defender"),
        (@"\Services\WinDefend", "Defender"),
        (@"\Services\Sense", "Defender"),
        (@"\Services\WdNisSvc", "Defender"),
        (@"\Services\SecurityHealthService", "Defender"),
        (@"\Services\wscsvc", "Defender"),
        (@"WindowsUpdate", "Windows Update"),
        (@"\Services\wuauserv", "Windows Update"),
        (@"\Services\UsoSvc", "Windows Update"),
        (@"\Services\WaaSMedicSvc", "Windows Update"),
        (@"SmartScreen", "SmartScreen"),
        (@"\Services\SharedAccess", "firewall"),
        (@"\Services\mpssvc", "firewall"),
        (@"\Services\BFE", "firewall"),
        (@"WindowsFirewall", "firewall"),
        (@"\EnableLUA", "UAC"),
        (@"\ConsentPromptBehavior", "UAC"),
        (@"\PromptOnSecureDesktop", "UAC"),
        (@"\FilterAdministratorToken", "UAC"),
        (@"BitLocker", "BitLocker"),
        (@"\FVE", "BitLocker"),
        (@"\Services\BDESVC", "BitLocker"),
        (@"\DeviceEncryption", "device encryption"),
        (@"\DeviceGuard", "VBS/HVCI"),
        (@"HypervisorEnforcedCodeIntegrity", "VBS/HVCI"),
        (@"\Memory Management", "CPU mitigations and page file"),
        (@"\Session Manager\kernel", "CPU mitigations"),
        (@"MitigationOptions", "CPU mitigations"),
        (@"PagingFiles", "page file"),
        (@"\WinRE", "WinRE"),
        (@"SystemRestorePointCreationFrequency", "restore-point frequency"),
        (@"\SystemRestore", "restore-point frequency"),
        (@"\UpdateOrchestrator", "Windows Update"),
        (@"\WaaSMedic", "Windows Update")
    ];

    private static readonly (string Prefix, string Area)[] FeaturePrefixes =
    [
        ("Windows-Defender", "Defender"),
        ("BitLocker", "BitLocker"),
        ("DeviceGuard", "VBS/HVCI")
    ];

    /// <summary>The protected area the target touches, or <c>null</c> when it is outside the floor.</summary>
    public static string? ProtectedArea(TuningTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        switch (target.Mechanism)
        {
            case TuningMechanism.RegistryValue:
            case TuningMechanism.PolicyValue:
            case TuningMechanism.StartupApproval:
            case TuningMechanism.ServiceStartType:
            case TuningMechanism.ScheduledTask:
                var full = target.Mechanism switch
                {
                    TuningMechanism.ServiceStartType => $@"\{ServiceTuning.KeyPath(target.Service ?? string.Empty)}\Start",
                    // Task folders share the registry names (\Windows Defender, \WindowsUpdate, \SystemRestore, \BitLocker).
                    TuningMechanism.ScheduledTask => target.Task ?? string.Empty,
                    _ => $@"\{target.Path}\{target.ValueName}",
                };
                return RegistryFragments
                    .Where(rule => full.Contains(rule.Fragment, StringComparison.OrdinalIgnoreCase))
                    .Select(rule => rule.Area)
                    .FirstOrDefault();
            case TuningMechanism.OptionalFeature:
                return FeaturePrefixes
                    .Where(rule => target.Feature?.StartsWith(rule.Prefix, StringComparison.OrdinalIgnoreCase) == true)
                    .Select(rule => rule.Area)
                    .FirstOrDefault();
            default:
                return null;
        }
    }
}
