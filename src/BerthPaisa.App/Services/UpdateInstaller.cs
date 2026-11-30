// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Security.Cryptography;
using System.Text.Json;
using BerthPaisa.Branding;
using BerthPaisa.Infrastructure.Updates;

namespace BerthPaisa.App.Services;

/// <summary>
/// Applies an update whose package was already verified against the signed manifest (<see cref="UpdateVerifier.DownloadAsync"/>).
/// The verified .nupkg is placed in a private local folder with a release index, and Velopack installs it from there. Velopack
/// re-checks the package hash from that index before applying. Workspace data lives outside the install folder and is not touched;
/// the next unlock runs any schema upgrade behind a verified checkpoint.
/// </summary>
internal static class UpdateInstaller
{
    public static bool IsInstalledBuild
    {
        get
        {
            try { return new Velopack.UpdateManager(AppContext.BaseDirectory).IsInstalled; }
            catch (Exception) { return false; }
        }
    }

    /// <summary>Writes the Velopack release index for one full package in <paramref name="dir"/>.</summary>
    public static void WriteReleaseIndex(string dir, UpdateManifest m, string packagePath)
    {
        string sha1;
        using (var fs = File.OpenRead(packagePath)) sha1 = Convert.ToHexString(SHA1.HashData(fs));
        var index = new
        {
            Assets = new[]
            {
                // Same shape as the releases.win.json that `vpk pack` writes.
                new { PackageId = Brand.PackageId, Version = m.Version, Type = "Full", FileName = Path.GetFileName(packagePath), SHA1 = sha1, SHA256 = m.PackageSha256.ToUpperInvariant(), Size = m.PackageSize },
            },
        };
        File.WriteAllText(Path.Combine(dir, "releases.win.json"), JsonSerializer.Serialize(index));
    }

    /// <summary>Installs the verified package and restarts. Returns an error message instead when it can't be applied.</summary>
    public static async Task<string?> ApplyAsync(string dir, UpdateManifest m, string packagePath)
    {
        if (!packagePath.EndsWith(".nupkg", StringComparison.OrdinalIgnoreCase)) return "This update is an installer. Close BerthPaisa and run it from the updates folder.";
        if (!IsInstalledBuild) return "Updates can only be applied to an installed copy of BerthPaisa.";
        WriteReleaseIndex(dir, m, packagePath);
        var um = new Velopack.UpdateManager(dir);
        var info = await um.CheckForUpdatesAsync();
        if (info is null) return "The downloaded package is not newer than this version.";
        await um.DownloadUpdatesAsync(info);
        um.ApplyUpdatesAndRestart(info);
        return null;
    }
}
