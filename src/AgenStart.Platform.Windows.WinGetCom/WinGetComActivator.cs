using System.Runtime.InteropServices;
using Microsoft.Management.Deployment;
using WinRT;

namespace AgenStart.Platform.Windows.WinGetCom;

/// <summary>
/// Creates the out-of-process WinGet COM objects by CLSID, the way <c>Microsoft.WinGet.Client</c> does.
/// Every object, options included, comes from the server: the in-process factory is disabled in the
/// project file (<c>MicrosoftManagementDeployment-FactoryLinkage=none</c>).
/// </summary>
internal static class WinGetComActivator
{
    private static readonly Guid PackageManagerClsid = new("C53A4F16-787E-42A4-B304-29EFFB4BF597");
    private static readonly Guid FindPackagesOptionsClsid = new("572DED96-9C60-4526-8F92-EE7D91D38C1A");
    private static readonly Guid PackageMatchFilterClsid = new("D02C9DAF-99DC-429C-B503-4E504E4AB000");
    private static readonly Guid DownloadOptionsClsid = new("4CBABE76-7322-4BE4-9CEA-2589A80682DC");

    // REGDB_E_CLASSNOTREG, ERROR_FILE_NOT_FOUND, ERROR_INSTALL_PACKAGE_NOT_FOUND, E_ACCESSDENIED:
    // the server is missing, not registered for this user, or refuses this process.
    private static readonly int[] UnavailableHResults =
    [
        unchecked((int)0x80040154),
        unchecked((int)0x80070002),
        unchecked((int)0x80073D54),
        unchecked((int)0x80070005)
    ];

    public static PackageManager CreatePackageManager() => Create<PackageManager>(PackageManagerClsid);

    public static FindPackagesOptions CreateFindPackagesOptions() => Create<FindPackagesOptions>(FindPackagesOptionsClsid);

    public static PackageMatchFilter CreatePackageMatchFilter() => Create<PackageMatchFilter>(PackageMatchFilterClsid);

    public static DownloadOptions CreateDownloadOptions() => Create<DownloadOptions>(DownloadOptionsClsid);

    public static bool IsUnavailable(Exception exception) =>
        exception is InvalidCastException ||
        (exception is COMException or UnauthorizedAccessException or FileNotFoundException &&
         Array.IndexOf(UnavailableHResults, exception.HResult) >= 0);

    private static T Create<T>(Guid clsid)
    {
        var type = Type.GetTypeFromCLSID(clsid, throwOnError: true)!;
        var instance = Activator.CreateInstance(type)
            ?? throw new COMException("The WinGet COM server returned no object.", unchecked((int)0x80040154));
        var pointer = Marshal.GetIUnknownForObject(instance);
        try
        {
            return MarshalInterface<T>.FromAbi(pointer);
        }
        finally
        {
            Marshal.Release(pointer);
        }
    }
}
