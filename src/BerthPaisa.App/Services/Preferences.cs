// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Text.Json;
using BerthPaisa.Infrastructure.IO;

namespace BerthPaisa.App.Services;

/// <summary>
/// Device-level preferences that are needed before a workspace is unlocked (appearance, last workspace).
/// Contains nothing financial. Workspace-level settings (auto-lock, currency, defaults) live inside the encrypted database.
/// </summary>
public sealed class Preferences
{
    public string Theme { get; set; } = "system";          // system | light | dark
    public string Accent { get; set; } = "#0A72E8";
    public string Density { get; set; } = "comfortable";   // comfortable | compact
    public bool SidebarCollapsed { get; set; }
    public Guid? LastWorkspaceId { get; set; }
    public bool ExcludeFromScreenCapture { get; set; }
    public bool CheckForUpdates { get; set; }               // off by default; manual control
    /// <summary>HTTPS address of the signed update manifest. Empty by default: no update server is configured.</summary>
    public string? UpdateSourceUrl { get; set; }
    public double? WindowWidth { get; set; }
    public double? WindowHeight { get; set; }

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static Preferences Load(string path)
    {
        try
        {
            if (File.Exists(path)) return JsonSerializer.Deserialize<Preferences>(File.ReadAllBytes(path), Json) ?? new Preferences();
        }
        catch (Exception ex) when (ex is JsonException or IOException) { }
        return new Preferences();
    }

    public void Save(string path)
    {
        try { AtomicFile.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(this, Json)); }
        catch (IOException) { }
    }
}
