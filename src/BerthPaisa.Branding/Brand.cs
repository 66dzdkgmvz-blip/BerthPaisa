// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Reflection;

namespace BerthPaisa.Branding;

/// <summary>
/// Runtime access to product identity. Values originate in /Branding.props and are
/// embedded as assembly metadata at build time, so there is exactly one place to edit.
/// </summary>
public static class Brand
{
    private static readonly IReadOnlyDictionary<string, string> Values =
        typeof(Brand).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Where(a => a.Key.StartsWith("Brand", StringComparison.Ordinal) && a.Value is not null)
            .ToDictionary(a => a.Key, a => a.Value!);

    public static string AppName => Get("BrandAppName");
    public static string CreatorLine => Get("BrandCreatorLine");
    public static string CopyrightHolder => Get("BrandCopyrightHolder");
    public static string CopyrightYear => Get("BrandCopyrightYear");
    public static string CopyrightNotice => Get("BrandCopyrightNotice");
    public static string PackageId => Get("BrandPackageId");
    public static string DataFolderName => Get("BrandDataFolderName");
    public static string Version => Get("BrandVersion");

    /// <summary>Root for all user data. Separate from the install directory by design.</summary>
    public static string DefaultDataRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), DataFolderName, "Data");

    private static string Get(string key) =>
        Values.TryGetValue(key, out var v) ? v : throw new InvalidOperationException($"Branding value '{key}' missing from build.");
}
