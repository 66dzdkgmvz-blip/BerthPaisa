// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Text.Json;
using BerthPaisa.Application.Settings;
using BerthPaisa.Infrastructure.Workspaces;
using Dapper;

namespace BerthPaisa.Infrastructure.Persistence.Repositories;

public sealed class SettingsRepository(WorkspaceSession session) : ISettingsRepository
{
    private const string Key = "workspace.settings";
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public async Task<WorkspaceSettings> LoadAsync()
    {
        var raw = await GetAsync(Key);
        if (raw is null) return new WorkspaceSettings();
        try { return JsonSerializer.Deserialize<WorkspaceSettings>(raw, Json) ?? new WorkspaceSettings(); }
        catch (JsonException) { return new WorkspaceSettings(); }
    }

    public Task SaveAsync(WorkspaceSettings settings) => SetAsync(Key, JsonSerializer.Serialize(settings, Json));

    public Task<string?> GetAsync(string key) =>
        session.RunAsync(c => c.QueryFirstOrDefault<string>("SELECT value FROM app_settings WHERE key = @key", new { key }));

    public Task SetAsync(string key, string? value) =>
        session.RunAsync(c =>
        {
            if (value is null) c.Execute("DELETE FROM app_settings WHERE key = @key", new { key });
            else c.Execute("INSERT INTO app_settings(key, value) VALUES (@key, @value) ON CONFLICT(key) DO UPDATE SET value = excluded.value", new { key, value });
        });
}
