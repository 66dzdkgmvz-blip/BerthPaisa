// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using BerthPaisa.Application.Workspaces;
using BerthPaisa.Infrastructure.Crypto;
using BerthPaisa.Infrastructure.Diagnostics;
using BerthPaisa.Infrastructure.Persistence;
using BerthPaisa.Infrastructure.Workspaces;
using Microsoft.Data.Sqlite;

namespace BerthPaisa.Infrastructure.Tests.Slice;

public class MigrationAndRecoveryTests
{
    private const string Password = "correct horse battery staple";

    private static (SqliteConnection Conn, SecretKey Key, string Dir) NewDb()
    {
        var dir = Path.Combine(Path.GetTempPath(), "berthpaisa-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var key = SecretKey.Generate();
        return (EncryptedDatabase.OpenKeyed(Path.Combine(dir, "db.sqlite"), key, SqliteOpenMode.ReadWriteCreate), key, dir);
    }

    private static long Count(SqliteConnection c, string table)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"SELECT count(*) FROM {table};";
        return (long)cmd.ExecuteScalar()!;
    }

    [Fact]
    public void Embedded_migrations_apply_in_order_and_are_idempotent()
    {
        var (conn, key, dir) = NewDb();
        using (conn) using (key)
        {
            var runner = MigrationRunner.FromEmbeddedResources();
            var first = runner.Run(conn, key, new CheckpointStore(Path.Combine(dir, "cp")));
            Assert.Equal(0, first.FromVersion);
            Assert.Equal(runner.LatestVersion, first.ToVersion);
            Assert.Null(first.Checkpoint); // fresh database: nothing to protect
            var second = runner.Run(conn, key, new CheckpointStore(Path.Combine(dir, "cp")));
            Assert.Equal(second.FromVersion, second.ToVersion);
        }
    }

    [Fact]
    public void Upgrade_of_existing_data_creates_verified_checkpoint_first()
    {
        var (conn, key, dir) = NewDb();
        using (conn) using (key)
        {
            var v1 = new MigrationRunner([new Migration(1, "one", "CREATE TABLE t(x INTEGER); INSERT INTO t VALUES (1),(2);")]);
            v1.Run(conn, key, new CheckpointStore(Path.Combine(dir, "cp")));

            var v2 = new MigrationRunner([.. v1.Migrations, new Migration(2, "two", "ALTER TABLE t ADD COLUMN y TEXT;")]);
            var result = v2.Run(conn, key, new CheckpointStore(Path.Combine(dir, "cp")));
            Assert.NotNull(result.Checkpoint);
            Assert.True(result.Checkpoint!.Verified);

            using var cp = EncryptedDatabase.OpenKeyed(result.Checkpoint.DatabasePath, key, SqliteOpenMode.ReadOnly);
            Assert.Equal(2, Count(cp, "t"));
            Assert.Equal(1, MigrationRunner.CurrentVersion(cp));
        }
    }

    [Fact]
    public void Failing_migration_rolls_back_and_leaves_previous_version_intact()
    {
        var (conn, key, dir) = NewDb();
        using (conn) using (key)
        {
            var v1 = new MigrationRunner([new Migration(1, "one", "CREATE TABLE t(x INTEGER); INSERT INTO t VALUES (1);")]);
            v1.Run(conn, key, new CheckpointStore(Path.Combine(dir, "cp")));
            var bad = new MigrationRunner([.. v1.Migrations, new Migration(2, "bad", "ALTER TABLE t ADD COLUMN y TEXT; THIS IS NOT SQL;")]);

            var ex = Assert.Throws<MigrationFailedException>(() => bad.Run(conn, key, new CheckpointStore(Path.Combine(dir, "cp"))));
            Assert.NotNull(ex.Checkpoint);
            Assert.Equal(1, MigrationRunner.CurrentVersion(conn));
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT count(*) FROM pragma_table_info('t') WHERE name='y';";
            Assert.Equal(0L, (long)cmd.ExecuteScalar()!); // partial DDL was rolled back
        }
    }

    [Fact]
    public void Newer_schema_is_refused()
    {
        var (conn, key, dir) = NewDb();
        using (conn) using (key)
        {
            new MigrationRunner([new Migration(1, "a", "SELECT 1;"), new Migration(2, "b", "SELECT 1;")]).Run(conn, key, new CheckpointStore(dir));
            Assert.Throws<NewerSchemaException>(() => new MigrationRunner([new Migration(1, "a", "SELECT 1;")]).Run(conn, key, new CheckpointStore(dir)));
        }
    }

    [Fact]
    public void Changed_migration_text_is_detected()
    {
        var (conn, key, dir) = NewDb();
        using (conn) using (key)
        {
            new MigrationRunner([new Migration(1, "a", "SELECT 1;")]).Run(conn, key, new CheckpointStore(dir));
            Assert.Throws<MigrationFailedException>(() => new MigrationRunner([new Migration(1, "a", "SELECT 2;")]).Run(conn, key, new CheckpointStore(dir)));
        }
    }

    [Fact]
    public async Task Checkpoint_restore_reverts_data_and_quarantines_the_replaced_database()
    {
        using var root = new TempDataRoot();
        var created = root.Store().Create("Personal", Password);
        var id = created.Workspace.Id;

        string checkpointId;
        using (var s = await root.Store().UnlockAsync(id, UnlockMethod.Password, Password, TestContext.Current.CancellationToken))
        {
            await Exec(s, "INSERT INTO app_settings VALUES ('k','before');");
            checkpointId = (await s.CreateCheckpointAsync("manual")).Id;
            await Exec(s, "UPDATE app_settings SET value='after' WHERE key='k';");
        }

        var recovery = new WorkspaceRecovery(root.Store(), root.Log);
        Assert.Contains(recovery.ListCheckpoints(id), c => c.Id == checkpointId && c.Verified);
        using (var dek = recovery.UnwrapKey(id, UnlockMethod.Password, Password))
            recovery.RestoreCheckpoint(id, dek, checkpointId);

        using (var s = await root.Store().UnlockAsync(id, UnlockMethod.Password, Password, TestContext.Current.CancellationToken))
        {
            var v = await s.RunAsync(c => { using var cmd = c.CreateCommand(); cmd.CommandText = "SELECT value FROM app_settings WHERE key='k'"; return (string)cmd.ExecuteScalar()!; });
            Assert.Equal("before", v);
        }
        var paths = root.Store().PathsFor(id);
        Assert.Single(Directory.GetDirectories(paths.Quarantine));
        Assert.True(File.Exists(Path.Combine(Directory.GetDirectories(paths.Quarantine)[0], "workspace.db")));
        Assert.Contains(recovery.History(id), l => l.Contains("\"restored\""));
    }

    [Fact]
    public async Task Failed_restore_leaves_the_existing_workspace_unchanged()
    {
        using var root = new TempDataRoot();
        var created = root.Store().Create("Personal", Password);
        var id = created.Workspace.Id;
        string checkpointId;
        using (var s = await root.Store().UnlockAsync(id, UnlockMethod.Password, Password, TestContext.Current.CancellationToken))
        {
            await Exec(s, "INSERT INTO app_settings VALUES ('k','current');");
            checkpointId = (await s.CreateCheckpointAsync("manual")).Id;
        }
        // Corrupt the checkpoint file.
        var cpPath = Path.Combine(root.Store().PathsFor(id).Checkpoints, checkpointId + ".db");
        var bytes = File.ReadAllBytes(cpPath);
        for (var i = 4096; i < Math.Min(bytes.Length, 8192); i++) bytes[i] ^= 0x5A;
        File.WriteAllBytes(cpPath, bytes);

        var recovery = new WorkspaceRecovery(root.Store(), root.Log);
        using (var dek = recovery.UnwrapKey(id, UnlockMethod.Password, Password))
            Assert.ThrowsAny<Exception>(() => recovery.RestoreCheckpoint(id, dek, checkpointId));

        using var s2 = await root.Store().UnlockAsync(id, UnlockMethod.Password, Password, TestContext.Current.CancellationToken);
        var v = await s2.RunAsync(c => { using var cmd = c.CreateCommand(); cmd.CommandText = "SELECT value FROM app_settings WHERE key='k'"; return (string)cmd.ExecuteScalar()!; });
        Assert.Equal("current", v);
    }

    [Fact]
    public void Checkpoint_retention_keeps_newest()
    {
        var (conn, key, dir) = NewDb();
        using (conn) using (key)
        {
            EncryptedDatabase.Exec(conn, "CREATE TABLE t(x);");
            var store = new CheckpointStore(Path.Combine(dir, "cp"), retention: 2);
            for (var i = 0; i < 4; i++) { store.Create(conn, key, $"n{i}", 1); Thread.Sleep(5); }
            var list = store.List();
            Assert.Equal(2, list.Count);
            Assert.EndsWith("n3", list[0].Id);
        }
    }

    private static Task Exec(WorkspaceSession s, string sql) => s.RunAsync(c => EncryptedDatabase.Exec(c, sql));
}

public class LogRedactionTests
{
    [Fact]
    public void Only_allow_listed_safe_values_are_written()
    {
        var dir = Path.Combine(Path.GetTempPath(), "berthpaisa-tests", Guid.NewGuid().ToString("N"));
        var log = new AppLog(dir);
        log.Info("txn.saved", ("description", "Dinner with Priya at Nobu"), ("amount", 123.45m), ("count", 3), ("method", "password"));
        log.Info("x", ("status", "my secret password!"), ("rows", 12m));
        log.Error("boom", new InvalidOperationException("Account 4111111111111111 balance 9,000"));

        var text = File.ReadAllText(log.CurrentFile!);
        Assert.DoesNotContain("Priya", text);
        Assert.DoesNotContain("123.45", text);
        Assert.DoesNotContain("secret", text);
        Assert.DoesNotContain("4111", text);
        Assert.DoesNotContain("9,000", text);
        Assert.Contains("count=3", text);
        Assert.Contains("method=password", text);
        Assert.Contains("errorType=InvalidOperationException", text);
        Directory.Delete(dir, true);
    }
}
