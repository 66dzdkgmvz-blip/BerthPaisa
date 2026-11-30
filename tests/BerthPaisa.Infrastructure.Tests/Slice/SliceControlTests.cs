// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Diagnostics;
using System.Text;
using BerthPaisa.Application.Workspaces;
using BerthPaisa.Infrastructure.Crypto;
using BerthPaisa.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;

namespace BerthPaisa.Infrastructure.Tests.Slice;

public class SliceControlTests(ITestOutputHelper output)
{
    [Fact]
    public void Control_plaintext_scan_detects_marker_in_an_unencrypted_database()
    {
        EncryptedDatabase.EnsureNativeLibrary();
        var path = Path.Combine(Path.GetTempPath(), "berthpaisa-tests", Guid.NewGuid().ToString("N") + ".db");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using (var c = new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            c.Open();
            EncryptedDatabase.Exec(c, "CREATE TABLE t(x TEXT); INSERT INTO t VALUES ('PLAINTEXT_MARKER_7781_ZEBRA');");
        }
        var text = Encoding.Latin1.GetString(File.ReadAllBytes(path));
        Assert.Contains("PLAINTEXT_MARKER_7781_ZEBRA", text);
        Assert.Contains("SQLite format 3", text);
        File.Delete(path);
    }

    [Fact]
    public void Fts5_is_available_in_the_encrypted_build()
    {
        var dir = Path.Combine(Path.GetTempPath(), "berthpaisa-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        using var key = SecretKey.Generate();
        using var c = EncryptedDatabase.OpenKeyed(Path.Combine(dir, "f.db"), key, SqliteOpenMode.ReadWriteCreate);
        EncryptedDatabase.Exec(c, "CREATE VIRTUAL TABLE s USING fts5(body); INSERT INTO s VALUES ('coffee at blue bottle');");
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT count(*) FROM s WHERE s MATCH 'blue*';";
        Assert.Equal(1L, (long)cmd.ExecuteScalar()!);
    }

    [Fact]
    public async Task Measure_create_and_unlock_cost()
    {
        using var root = new TempDataRoot();
        var sw = Stopwatch.StartNew();
        var created = root.Store().Create("Timing", "correct horse battery staple");
        var createMs = sw.ElapsedMilliseconds;
        sw.Restart();
        using (await root.Store().UnlockAsync(created.Workspace.Id, UnlockMethod.Password, "correct horse battery staple", TestContext.Current.CancellationToken)) { }
        var unlockMs = sw.ElapsedMilliseconds;
        sw.Restart();
        using var k = SecretKey.Generate();
        using (EncryptedDatabase.OpenKeyed(Path.Combine(root.Path, "x.db"), k, SqliteOpenMode.ReadWriteCreate)) { }
        var openMs = sw.ElapsedMilliseconds;
        output.WriteLine($"create={createMs}ms unlock(argon2id+open+checks)={unlockMs}ms keyed-open={openMs}ms");
        Assert.True(unlockMs < 10_000);
    }
}
