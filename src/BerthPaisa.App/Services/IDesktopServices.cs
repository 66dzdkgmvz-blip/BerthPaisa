// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
namespace BerthPaisa.App.Services;

public sealed record FileType(string Name, params string[] Patterns);

/// <summary>
/// Privileged desktop operations available to view models. File paths only ever originate from
/// operating-system pickers, never from typed or imported text.
/// </summary>
public interface IDesktopServices
{
    Task CopyTextAsync(string text);
    Task<string?> PickSaveFileAsync(string title, string suggestedName, params FileType[] types);
    Task<string?> PickOpenFileAsync(string title, params FileType[] types);
    void SetScreenCaptureExclusion(bool exclude);
    void OpenWithShell(string path);
}

/// <summary>No-op implementation for headless tests.</summary>
public sealed class NullDesktopServices : IDesktopServices
{
    public string? NextOpenPath { get; set; }
    public string? NextSavePath { get; set; }
    public string? LastCopied { get; private set; }
    public Task CopyTextAsync(string text) { LastCopied = text; return Task.CompletedTask; }
    public Task<string?> PickSaveFileAsync(string title, string suggestedName, params FileType[] types) => Task.FromResult(NextSavePath);
    public Task<string?> PickOpenFileAsync(string title, params FileType[] types) => Task.FromResult(NextOpenPath);
    public void SetScreenCaptureExclusion(bool exclude) { }
    public void OpenWithShell(string path) { }
}
