// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using BerthPaisa.Application.Notifications;
using BerthPaisa.Infrastructure.Workspaces;
using Dapper;
using static BerthPaisa.Infrastructure.Persistence.Db;

namespace BerthPaisa.Infrastructure.Persistence.Repositories;

public sealed class SqliteNotificationStateStore : INotificationStateStore
{
    private readonly WorkspaceSession _s;

    public SqliteNotificationStateStore(WorkspaceSession session)
    {
        Init();
        _s = session;
    }

    public Task<IReadOnlySet<string>> DismissedAsync() =>
        _s.RunAsync<IReadOnlySet<string>>(c => c.Query<string>("SELECT key FROM notification_state WHERE dismissed_utc IS NOT NULL").ToHashSet(StringComparer.Ordinal));

    public Task DismissAsync(string key) =>
        _s.RunAsync(c => c.Execute("INSERT INTO notification_state(key, dismissed_utc) VALUES (@key, @now) ON CONFLICT(key) DO UPDATE SET dismissed_utc = excluded.dismissed_utc",
            new { key = key.Length > 200 ? key[..200] : key, now = Now() }));

    public Task ResetAsync() => _s.RunAsync(c => c.Execute("DELETE FROM notification_state"));
}
