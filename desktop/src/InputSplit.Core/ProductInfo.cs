// Product identity shared by the desktop shell, smoke harness and tests.
// The values are generated from the repository root product.json into assembly metadata.
using System.Reflection;

namespace InputSplit.Core;

public static class ProductInfo
{
    private static readonly IReadOnlyDictionary<string, string> Metadata =
        typeof(ProductInfo).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Where(attribute => !string.IsNullOrEmpty(attribute.Key) && attribute.Value is not null)
            .ToDictionary(attribute => attribute.Key!, attribute => attribute.Value!, StringComparer.Ordinal);

    private static string Required(string key) =>
        Metadata.TryGetValue(key, out var value) && value.Length > 0
            ? value
            : throw new InvalidOperationException($"Missing product metadata '{key}'; build through desktop/Directory.Build.props.");

    public static string Name =>
        Assembly().GetCustomAttribute<AssemblyProductAttribute>()?.Product
        ?? throw new InvalidOperationException("Missing AssemblyProduct metadata.");
    public static string Version => NativePaths.AppVersion;
    public static string Id => Required("ProductId");
    public static string Description => Assembly().GetCustomAttribute<AssemblyDescriptionAttribute>()?.Description ?? "";
    public static string Copyright => Assembly().GetCustomAttribute<AssemblyCopyrightAttribute>()?.Copyright ?? "";
    public static string License => Required("ProductLicense");
    public static string Repository => Required("ProductRepository");
    public static string RepositoryUrl => Required("ProductRepositoryUrl");
    public static string IssuesUrl => Required("ProductIssuesUrl");
    public static string LicenseUrl => Required("ProductLicenseUrl");
    public static string DocsUrl => Required("ProductDocsUrl");
    public static string ReleasesUrl => Required("ProductReleasesUrl");
    public static string LatestReleaseUrl => Required("ProductLatestReleaseUrl");
    public static string ReleasesApiUrl => Required("ProductReleasesApiUrl");
    public static string DonateUrl => Required("ProductDonateUrl");
    public static string AppUserModelId => Required("ProductAppUserModelId");
    public static string EmergencyHotkey => Required("ProductEmergencyHotkey");
    public static string InstallDirName => Required("ProductInstallDirName");
    public static string UninstallGuid => Required("ProductUninstallGuid");
    public static string HelperExeName => Required("ProductHelperExe");
    public static string PadExeName => Required("ProductPadExe");
    public static string HookDll64Name => Required("ProductHookDll64");
    public static string HookDll32Name => Required("ProductHookDll32");
    public static string AppExeName => Name + ".exe";
    public static string DesktopRuntime => Required("ProductRuntime");

    public static string UpdateAssetName(string version) => $"{Name}-Desktop-{version}-{DesktopRuntime}.zip";
    public static string UpdateChecksumName(string version) => $"{UpdateAssetName(version)}.sha256";

    private static Assembly Assembly() => typeof(ProductInfo).Assembly;
}
