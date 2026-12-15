using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace AgenStart.Platform.Windows.Tuning;

/// <summary>
/// Where the elevated helper keeps its journal: %ProgramData%\AgenStart\tuning. Any user can create folders under
/// ProgramData, so a folder that already exists is trusted only when Administrators or SYSTEM own it, it is not a
/// link and standard accounts have no write right in its DACL; otherwise a standard user could plant a journal that the helper would replay with admin rights.
/// </summary>
[SupportedOSPlatform("windows")]
public static class MachineTuningDirectory
{
    private static readonly SecurityIdentifier Administrators = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    private static readonly SecurityIdentifier LocalSystem = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier Users = new(WellKnownSidType.BuiltinUsersSid, null);

    public static string Prepare() =>
        Prepare(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));

    /// <summary>The journal folder, for reading only: the non-elevated app never creates it.</summary>
    public static string DefaultPath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "AgenStart", "tuning");

    public static string Prepare(string root) => Prepare(root, "tuning");

    /// <summary>The same trusted folder for another elevated helper, such as <c>uninstall</c> (P5).</summary>
    public static string Prepare(string root, string area)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(area);
        var product = Path.Combine(root, "AgenStart");
        var folder = Path.Combine(product, area);
        EnsureTrusted(product);
        EnsureTrusted(folder);
        return folder;
    }

    public static bool IsTrustedOwner(SecurityIdentifier? owner) => owner == Administrators || owner == LocalSystem;

    private const FileSystemRights AnyWrite = FileSystemRights.WriteData | FileSystemRights.AppendData | FileSystemRights.WriteAttributes
        | FileSystemRights.WriteExtendedAttributes | FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles
        | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;

    private static readonly SecurityIdentifier[] StandardAccounts =
    [
        Users,
        new(WellKnownSidType.AuthenticatedUserSid, null),
        new(WellKnownSidType.WorldSid, null),
        new(WellKnownSidType.InteractiveSid, null),
    ];

    /// <summary>A trusted owner is not enough: an allow rule that lets standard accounts write would let them plant a journal.</summary>
    public static bool LetsStandardUsersWrite(AuthorizationRuleCollection rules) =>
        rules.OfType<FileSystemAccessRule>().Any(rule => rule.AccessControlType == AccessControlType.Allow
            && (rule.FileSystemRights & AnyWrite) != 0
            && rule.IdentityReference is SecurityIdentifier sid && StandardAccounts.Contains(sid));

    private static void EnsureTrusted(string path)
    {
        var directory = new DirectoryInfo(path);
        if (!directory.Exists)
        {
            directory.Create(ProtectedSecurity());
            directory.Refresh();
        }

        if (directory.Attributes.HasFlag(FileAttributes.ReparsePoint)
            || !IsTrustedOwner(directory.GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier))
        {
            throw new UnauthorizedAccessException($"'{path}' is not owned by Administrators or SYSTEM; the elevated journal is not used.");
        }

        if (LetsStandardUsersWrite(directory.GetAccessControl(AccessControlSections.Access).GetAccessRules(true, true, typeof(SecurityIdentifier))))
        {
            throw new UnauthorizedAccessException($"Standard users can write to '{path}'; the elevated journal is not used.");
        }
    }

    private static DirectorySecurity ProtectedSecurity()
    {
        const InheritanceFlags Inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.SetOwner(Administrators);
        security.AddAccessRule(new FileSystemAccessRule(Administrators, FileSystemRights.FullControl, Inherit, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(LocalSystem, FileSystemRights.FullControl, Inherit, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(Users, FileSystemRights.ReadAndExecute, Inherit, PropagationFlags.None, AccessControlType.Allow));
        return security;
    }
}
