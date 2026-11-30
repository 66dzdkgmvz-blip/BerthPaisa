// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Text;
using System.Text.Json.Nodes;
using BerthPaisa.Application.Security;
using BerthPaisa.Application.Workspaces;
using BerthPaisa.Infrastructure.Crypto;
using BerthPaisa.Infrastructure.Persistence;
using BerthPaisa.Infrastructure.Workspaces;
using Microsoft.Data.Sqlite;

namespace BerthPaisa.Infrastructure.Tests.Slice;

public class EncryptedWorkspaceTests
{
    private const string Password = "correct horse battery staple";
    private const string Marker = "PLAINTEXT_MARKER_7781_ZEBRA";

    private static async Task InsertProfile(WorkspaceSession s, string name) =>
        await s.RunAsync(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "INSERT INTO profiles(id, name, kind, created_utc) VALUES ($id, $n, 'self', $t);";
            cmd.Parameters.AddWithValue("$id", Guid.CreateVersion7().ToString());
            cmd.Parameters.AddWithValue("$n", name);
            cmd.Parameters.AddWithValue("$t", DateTimeOffset.UtcNow.ToString("O"));
            cmd.ExecuteNonQuery();
        });

    private static Task<List<string>> ProfileNames(WorkspaceSession s) =>
        s.RunAsync(conn =>
        {
            var list = new List<string>();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT name FROM profiles ORDER BY created_utc;";
            using var r = cmd.ExecuteReader();
            while (r.Read()) list.Add(r.GetString(0));
            return list;
        });

    [Fact]
    public async Task Database_and_wal_contain_no_plaintext_and_data_survives_restart()
    {
        using var root = new TempDataRoot();
        var created = root.Store().Create("Personal", Password);

        using (var s = await root.Store().UnlockAsync(created.Workspace.Id, UnlockMethod.Password, Password, TestContext.Current.CancellationToken))
        {
            await InsertProfile(s, Marker);
            // Inspect the files while the WAL still holds the uncheckpointed page.
            AssertNoPlaintext(s.Paths);
        }
        var paths = root.Store().PathsFor(created.Workspace.Id);
        AssertNoPlaintext(paths);
        Assert.DoesNotContain(Marker, File.ReadAllText(paths.Keys));

        // "Restart": brand-new store instance, unlock again.
        using var s2 = await root.Store().UnlockAsync(created.Workspace.Id, UnlockMethod.Password, Password, TestContext.Current.CancellationToken);
        Assert.Contains(Marker, await ProfileNames(s2));
    }

    private static void AssertNoPlaintext(WorkspacePaths paths)
    {
        foreach (var f in Directory.EnumerateFiles(paths.Root, "workspace.db*"))
        {
            byte[] bytes;
            using (var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                bytes = new byte[fs.Length];
                fs.ReadExactly(bytes);
            }
            var text = Encoding.Latin1.GetString(bytes);
            Assert.DoesNotContain(Marker, text);
            Assert.DoesNotContain("CREATE TABLE", text);       // schema is encrypted too
            Assert.DoesNotContain("SQLite format 3", text);    // header is encrypted
        }
    }

    [Fact]
    public async Task Wrong_password_is_rejected_without_revealing_data()
    {
        using var root = new TempDataRoot();
        var created = root.Store().Create("Personal", Password);
        var ex = await Assert.ThrowsAsync<UnlockFailedException>(() =>
            root.Store().UnlockAsync(created.Workspace.Id, UnlockMethod.Password, "wrong password 123", TestContext.Current.CancellationToken));
        Assert.Equal("The password is incorrect.", ex.Message);
    }

    [Fact]
    public async Task Recovery_key_unlocks_with_flexible_formatting_and_allows_password_reset()
    {
        using var root = new TempDataRoot();
        var created = root.Store().Create("Personal", Password);
        Assert.Matches("^([0-9A-Z]{4}-){7}[0-9A-Z]{4}$", created.RecoveryKey);

        var sloppy = created.RecoveryKey.Replace("-", " ").ToLowerInvariant();
        using (var s = await root.Store().UnlockAsync(created.Workspace.Id, UnlockMethod.RecoveryKey, sloppy, TestContext.Current.CancellationToken))
        {
            s.ChangePassword("a brand new passphrase");
        }
        await Assert.ThrowsAsync<UnlockFailedException>(() =>
            root.Store().UnlockAsync(created.Workspace.Id, UnlockMethod.Password, Password, TestContext.Current.CancellationToken));
        using var s2 = await root.Store().UnlockAsync(created.Workspace.Id, UnlockMethod.Password, "a brand new passphrase", TestContext.Current.CancellationToken);
        Assert.NotNull(s2);
    }

    [Fact]
    public async Task Regenerated_recovery_key_invalidates_the_old_one()
    {
        using var root = new TempDataRoot();
        var created = root.Store().Create("Personal", Password);
        string fresh;
        using (var s = await root.Store().UnlockAsync(created.Workspace.Id, UnlockMethod.Password, Password, TestContext.Current.CancellationToken))
            fresh = s.RegenerateRecoveryKey();

        await Assert.ThrowsAsync<UnlockFailedException>(() =>
            root.Store().UnlockAsync(created.Workspace.Id, UnlockMethod.RecoveryKey, created.RecoveryKey, TestContext.Current.CancellationToken));
        using var ok = await root.Store().UnlockAsync(created.Workspace.Id, UnlockMethod.RecoveryKey, fresh, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Tampered_envelope_is_rejected()
    {
        using var root = new TempDataRoot();
        var created = root.Store().Create("Personal", Password);
        var keys = root.Store().PathsFor(created.Workspace.Id).Keys;
        var json = JsonNode.Parse(File.ReadAllText(keys))!;
        var env = json["envelopes"]!.AsArray().First(e => e!["kind"]!.GetValue<string>() == "password")!;
        var sealedBytes = Convert.FromBase64String(env["sealed"]!.GetValue<string>());
        sealedBytes[20] ^= 0x01;
        env["sealed"] = Convert.ToBase64String(sealedBytes);
        File.WriteAllText(keys, json.ToJsonString());

        await Assert.ThrowsAsync<UnlockFailedException>(() =>
            root.Store().UnlockAsync(created.Workspace.Id, UnlockMethod.Password, Password, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Envelope_from_another_workspace_cannot_be_transplanted()
    {
        using var root = new TempDataRoot();
        var a = root.Store().Create("A", Password);
        var b = root.Store().Create("B", Password);
        var keysA = root.Store().PathsFor(a.Workspace.Id).Keys;
        var keysB = root.Store().PathsFor(b.Workspace.Id).Keys;
        var ja = JsonNode.Parse(File.ReadAllText(keysA))!;
        var jb = JsonNode.Parse(File.ReadAllText(keysB))!;
        jb["envelopes"] = JsonNode.Parse(ja["envelopes"]!.ToJsonString());
        File.WriteAllText(keysB, jb.ToJsonString());

        await Assert.ThrowsAsync<UnlockFailedException>(() =>
            root.Store().UnlockAsync(b.Workspace.Id, UnlockMethod.Password, Password, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Kdf_parameters_below_minimum_are_refused()
    {
        var weak = new KdfParameters(KdfParameters.Argon2id, 1024, 1, 1, new byte[16]);
        Assert.Throws<System.Security.Cryptography.CryptographicException>(() => PasswordKdf.Derive("x", weak));
    }

    [Fact]
    public async Task Database_cannot_be_opened_with_a_different_key()
    {
        using var root = new TempDataRoot();
        var created = root.Store().Create("Personal", Password);
        using var wrong = SecretKey.Generate();
        Assert.Throws<WrongKeyOrCorruptException>(() =>
            EncryptedDatabase.OpenKeyed(root.Store().PathsFor(created.Workspace.Id).Database, wrong, SqliteOpenMode.ReadOnly).Dispose());
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Device_unlock_works_on_the_enrolling_device_only_and_password_still_works()
    {
        using var root = new TempDataRoot();
        var device = new FakeDeviceProtector();
        var created = root.Store(device).Create("Personal", Password);
        using (var s = await root.Store(device).UnlockAsync(created.Workspace.Id, UnlockMethod.Password, Password, TestContext.Current.CancellationToken))
        {
            await InsertProfile(s, "Me");
            await s.EnableDeviceUnlockAsync(device, TestContext.Current.CancellationToken);
        }

        Assert.True(root.Store(device).List().Single().DeviceUnlockEnabled);
        using (var viaDevice = await root.Store(device).UnlockAsync(created.Workspace.Id, UnlockMethod.Device, null, TestContext.Current.CancellationToken))
            Assert.Contains("Me", await ProfileNames(viaDevice));

        var otherDevice = new FakeDeviceProtector();
        await Assert.ThrowsAsync<UnlockFailedException>(() =>
            root.Store(otherDevice).UnlockAsync(created.Workspace.Id, UnlockMethod.Device, null, TestContext.Current.CancellationToken));

        device.Cancel = true;
        await Assert.ThrowsAsync<UnlockFailedException>(() =>
            root.Store(device).UnlockAsync(created.Workspace.Id, UnlockMethod.Device, null, TestContext.Current.CancellationToken));

        using var viaPassword = await root.Store(device).UnlockAsync(created.Workspace.Id, UnlockMethod.Password, Password, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Locked_session_refuses_further_access()
    {
        using var root = new TempDataRoot();
        var created = root.Store().Create("Personal", Password);
        var s = await root.Store().UnlockAsync(created.Workspace.Id, UnlockMethod.Password, Password, TestContext.Current.CancellationToken);
        s.Dispose();
        await Assert.ThrowsAnyAsync<ObjectDisposedException>(() => ProfileNames(s));
    }

    [Fact]
    public void Weak_password_is_refused_at_creation()
    {
        using var root = new TempDataRoot();
        Assert.Throws<WorkspaceException>(() => root.Store().Create("Personal", "short"));
        Assert.Empty(root.Store().List());
    }

    [Fact]
    public void Recovery_key_has_160_bits_and_normalises_confusables()
    {
        var k = RecoveryKey.Generate();
        Assert.Equal(32, RecoveryKey.Normalize(k).Length);
        Assert.Equal(RecoveryKey.Normalize("0000-1111"), RecoveryKey.Normalize("oooo-iIlL"));
        Assert.NotEqual(RecoveryKey.Generate(), RecoveryKey.Generate());
    }

    [Fact]
    public async Task Cancelled_device_prompt_is_reported_as_unlock_failure_not_crash()
    {
        using var root = new TempDataRoot();
        var created = root.Store(new NoDeviceKeyProtector()).Create("Personal", Password);
        var ex = await Assert.ThrowsAsync<UnlockFailedException>(() =>
            root.Store().UnlockAsync(created.Workspace.Id, UnlockMethod.Device, null, TestContext.Current.CancellationToken));
        Assert.IsType<DeviceKeyProtectorException>(ex.InnerException);
    }
}
