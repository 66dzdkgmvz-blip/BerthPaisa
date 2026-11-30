// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using BerthPaisa.Application.Debt;
using BerthPaisa.Application.Documents;
using BerthPaisa.Application.Ledger;
using BerthPaisa.Application.Notifications;
using BerthPaisa.Application.Planning;
using BerthPaisa.Application.PublicData;
using BerthPaisa.Application.Settings;
using BerthPaisa.Domain.Debt;
using BerthPaisa.Domain.Ledger;
using BerthPaisa.Domain.Planning;
using BerthPaisa.Infrastructure.Diagnostics;
using BerthPaisa.Infrastructure.Persistence;
using BerthPaisa.Infrastructure.Persistence.Repositories;
using BerthPaisa.Infrastructure.Tests.Ledger;
using BerthPaisa.Infrastructure.Updates;
using Dapper;

namespace BerthPaisa.Infrastructure.Tests.Recovery;

public class LedgerIntegrityTests
{
    [Fact]
    public async Task Clean_ledger_has_no_findings_and_each_corruption_is_reported()
    {
        await using var f = await LedgerFixture.CreateAsync();
        var (me, checking, card) = await f.BasicAsync();
        await f.Ledger.SaveAsync(new TransactionDraft { AccountId = checking.Id, Date = new(2026, 1, 2), Amount = -50m, Payee = "Store" });
        await f.Ledger.SaveAsync(new TransactionDraft { AccountId = checking.Id, Date = new(2026, 1, 3), Amount = -100m, Kind = TransactionKind.Transfer, TransferAccountId = card.Id });
        var docs = new DocumentService(f.Store, new SqliteAttachmentStore(f.Session));
        var doc = await docs.AddAsync(me.Id, "a.pdf", Encoding.ASCII.GetBytes("%PDF-1.4 x"));
        Assert.Empty(await LedgerIntegrity.RunAsync(f.Session));

        await f.Session.RunAsync(c =>
        {
            c.Execute("UPDATE transactions SET amount_minor = amount_minor - 1 WHERE kind = 'transfer' AND amount_minor > 0");   // breaks the pair and its split sum
            c.Execute("UPDATE splits SET amount_minor = -4000 WHERE transaction_id = (SELECT id FROM transactions WHERE payee = 'Store')");
        });
        File.Delete(Path.Combine(f.Session.Paths.Attachments, doc.Id.ToString("N") + ".bin"));
        File.WriteAllBytes(Path.Combine(f.Session.Paths.Attachments, Guid.NewGuid().ToString("N") + ".bin"), [1, 2, 3]);

        var findings = (await LedgerIntegrity.RunAsync(f.Session)).ToDictionary(x => x.Check, x => x.Count);
        Assert.Equal(1, findings["transfer-legs"]);
        Assert.Equal(2, findings["split-sums"]);
        Assert.Equal(1, findings["attachment-missing"]);
        Assert.Equal(1, findings["attachment-orphan"]);
    }
}

public class DiagnosticsTests
{
    [Fact]
    public async Task Diagnostics_bundle_contains_no_financial_data_or_user_identity()
    {
        await using var f = await LedgerFixture.CreateAsync();
        var (_, checking, _) = await f.BasicAsync();
        await f.Ledger.SaveAsync(new TransactionDraft { AccountId = checking.Id, Date = new(2026, 1, 2), Amount = -1234.56m, Payee = "SECRET-PAYEE-7731" });
        // Simulate careless log calls: values for non-allow-listed fields, money and paths must never reach the file.
        f.Root.Log.Info("test.event", ("payee", "SECRET-PAYEE-7731"), ("amount", 1234.56m), ("path", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)), ("count", 3));
        f.Root.Log.Error("test.failure", new InvalidOperationException("message with SECRET-PAYEE-7731"));

        var counts = await f.Session.RunAsync(c => CheckpointStore.TableCounts(c));
        var entries = DiagnosticsExport.Build("0.1.0", f.Root.Path, 1, f.Root.Log, 6, counts, await LedgerIntegrity.RunAsync(f.Session), ["{\"evt\":\"migration\"}"]);
        var all = string.Join("\n", entries.Select(e => e.Content));
        Assert.Contains(entries, e => e.Name == "system.txt");
        Assert.Contains(entries, e => e.Name.StartsWith("logs/", StringComparison.Ordinal));
        Assert.Contains("transactions: 1", all);
        Assert.Contains("count=3", all);
        Assert.DoesNotContain("SECRET-PAYEE", all);
        Assert.DoesNotContain("1234.56", all);
        Assert.DoesNotContain(Environment.UserName, all, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("message with", all);

        var zip = Path.Combine(f.Root.Path, "diag.zip");
        DiagnosticsExport.Save(entries, zip);
        using var archive = ZipFile.OpenRead(zip);
        Assert.Equal(entries.Count, archive.Entries.Count);
    }
}

public class UpdateVerifierTests
{
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request.RequestUri!);
            return Task.FromResult(respond(request));
        }
    }

    private static (byte[] Private, Dictionary<string, string> Trusted) Key()
    {
        using var k = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return (k.ExportPkcs8PrivateKey(), new Dictionary<string, string> { ["test-key"] = Convert.ToBase64String(k.ExportSubjectPublicKeyInfo()) });
    }

    private static readonly byte[] Package = RandomNumberGenerator.GetBytes(4096);

    private static UpdateManifest Manifest(string version = "0.2.0", string url = "https://updates.example.invalid/BerthPaisa-0.2.0-full.nupkg") =>
        new("BerthPaisa", version, DateTimeOffset.UtcNow, url, Convert.ToHexString(SHA256.HashData(Package)), Package.Length, "BerthPaisa-0.2.0-full.nupkg", null, "Fixes");

    [Fact]
    public async Task Signed_manifest_is_verified_and_package_checksum_enforced()
    {
        var (priv, trusted) = Key();
        var envelope = UpdateVerifier.Sign(Manifest(), "test-key", priv);
        var handler = new Handler(r => r.RequestUri!.AbsolutePath.EndsWith(".json", StringComparison.Ordinal)
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(envelope) }
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Package) });
        var v = new UpdateVerifier(handler, trusted);

        var check = await v.CheckAsync(new Uri("https://updates.example.invalid/stable.json"), "0.1.0", TestContext.Current.CancellationToken);
        Assert.True(check.Available);
        Assert.False((await v.CheckAsync(new Uri("https://updates.example.invalid/stable.json"), "0.2.0", TestContext.Current.CancellationToken)).Available);

        using var root = new TempDataRoot();
        var path = await v.DownloadAsync(check.Manifest!, root.Path, TestContext.Current.CancellationToken);
        Assert.Equal(Package, File.ReadAllBytes(path));

        // A package that doesn't match the signed checksum is discarded.
        var evil = new UpdateVerifier(new Handler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(RandomNumberGenerator.GetBytes(4096)) }), trusted);
        var dir2 = Path.Combine(root.Path, "evil");
        await Assert.ThrowsAsync<UpdateVerificationException>(() => evil.DownloadAsync(check.Manifest!, dir2, TestContext.Current.CancellationToken));
        Assert.Empty(Directory.GetFiles(dir2));
        var bigger = new UpdateVerifier(new Handler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([.. Package, 0]) }), trusted);
        await Assert.ThrowsAsync<UpdateVerificationException>(() => bigger.DownloadAsync(check.Manifest!, dir2, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Tampered_unsigned_untrusted_or_unsafe_manifests_are_rejected()
    {
        var (priv, trusted) = Key();
        var v = new UpdateVerifier(trustedKeys: trusted);
        var good = UpdateVerifier.Sign(Manifest(), "test-key", priv);
        Assert.Equal("0.2.0", v.Verify(good).Version);

        // Change one field inside the signed manifest.
        var doc = System.Text.Json.JsonDocument.Parse(good).RootElement;
        var manifestJson = Encoding.UTF8.GetString(Convert.FromBase64String(doc.GetProperty("manifest").GetString()!)).Replace("0.2.0", "9.9.9");
        var tampered = good.Replace(doc.GetProperty("manifest").GetString()!, Convert.ToBase64String(Encoding.UTF8.GetBytes(manifestJson)));
        Assert.Throws<UpdateVerificationException>(() => v.Verify(tampered));

        var (otherPriv, _) = Key();
        Assert.Throws<UpdateVerificationException>(() => v.Verify(UpdateVerifier.Sign(Manifest(), "test-key", otherPriv)));      // wrong signer
        Assert.Throws<UpdateVerificationException>(() => v.Verify(UpdateVerifier.Sign(Manifest(), "unknown-key", priv)));       // untrusted key id
        Assert.Throws<UpdateVerificationException>(() => v.Verify(UpdateVerifier.Sign(Manifest(url: "http://updates.example.invalid/p.nupkg"), "test-key", priv)));
        Assert.Throws<UpdateVerificationException>(() => v.Verify(UpdateVerifier.Sign(Manifest() with { PackageFileName = "..\\..\\evil.exe" }, "test-key", priv)));
        Assert.Throws<UpdateVerificationException>(() => v.Verify(UpdateVerifier.Sign(Manifest() with { Product = "Other" }, "test-key", priv)));
        Assert.Throws<UpdateVerificationException>(() => v.Verify("{not json"));
        Assert.True(UpdateVerifier.IsNewer("0.10.0", "0.9.1"));
        Assert.False(UpdateVerifier.IsNewer("0.1.0", "0.1.0"));
        // The production trust store holds exactly the compiled-in release key.
        Assert.Single(UpdateVerifier.TrustedKeys);
        Assert.Throws<UpdateVerificationException>(() => new UpdateVerifier().Verify(good));
    }

    [Fact]
    public async Task Update_source_must_be_https()
    {
        var v = new UpdateVerifier(new Handler(_ => new HttpResponseMessage(HttpStatusCode.OK)));
        await Assert.ThrowsAsync<UpdateVerificationException>(() => v.CheckAsync(new Uri("http://updates.example.invalid/stable.json"), "0.1.0", TestContext.Current.CancellationToken));
    }
}

public class NotificationTests
{
    private sealed class NullProvider : IPublicDataProvider
    {
        public string ProviderId => "none";
        public string DisplayName => "none";
        public Task<PublicFetchResult> FetchAsync(PublicSeriesId series, CancellationToken ct) => throw new PublicDataException("offline");
    }

    [Fact]
    public async Task Bills_cards_low_balance_and_backup_notices_and_dismissal()
    {
        await using var f = await LedgerFixture.CreateAsync();
        var (me, checking, card) = await f.BasicAsync();
        var store = new SqlitePlanningStore(f.Session);
        var planning = new PlanningService(f.Store, f.Ledger, store, () => LedgerFixture.Today);
        var debt = new DebtService(f.Store, f.Ledger, new SqliteDebtStore(f.Session), () => LedgerFixture.Today);
        var svc = new NotificationService(planning, debt, new PublicDataService(new NullProvider(), new SqlitePublicDataStore(f.Session), () => DateTimeOffset.UtcNow),
            new SqliteNotificationStateStore(f.Session), () => LedgerFixture.Today);

        // Rent due on the 13th (overdue on the 15th), internet on the 17th (upcoming); rent alone takes cash below the threshold.
        await store.SaveScheduleAsync(new Schedule(Guid.CreateVersion7(), me.Id, "Rent", ScheduleKind.Bill, checking.Id, null, null, 1900m, false,
            new RecurrenceRule(Frequency.Monthly, new(2026, 1, 13)), true));
        await store.SaveScheduleAsync(new Schedule(Guid.CreateVersion7(), me.Id, "Internet", ScheduleKind.Bill, checking.Id, null, null, 60m, false,
            new RecurrenceRule(Frequency.Monthly, new(2026, 1, 17)), true));
        await f.Ledger.SaveAsync(new TransactionDraft { AccountId = card.Id, Date = new(2026, 6, 1), Amount = -300m, Payee = "Shop" });
        await debt.Store.SaveCardTermsAsync(new CreditCardTerms(card.Id, "Bank", "Visa", 0.2m, null, null, null, null, 25, 18, 300m, new(2026, 5, 25), 25m,
            new MinimumPaymentRule(), 0, null, RewardKind.None, 0, 1, [], false));

        var s = new WorkspaceSettings { LowBalanceThreshold = 200m, BackupReminderDays = 30 };
        var notes = await svc.BuildAsync(ProfileScope.Single(me.Id), s);
        Assert.Contains(notes, n => n.Kind == NotificationKinds.Bills && n.Title == "Rent is overdue");
        Assert.Contains(notes, n => n.Kind == NotificationKinds.Bills && n.Title.StartsWith("Internet due", StringComparison.Ordinal));
        Assert.Contains(notes, n => n.Kind == NotificationKinds.CardDue && n.Title == "Rewards Card payment due Jun 18");
        Assert.Contains(notes, n => n.Kind == NotificationKinds.Backup && n.Title == "No backup yet");
        Assert.All(notes, n => Assert.DoesNotContain("Everyday Checking", n.Detail));

        // Recent backup → no reminder; disabled kind → none of that kind.
        var quiet = await svc.BuildAsync(ProfileScope.Single(me.Id), s with { LastBackupUtc = DateTimeOffset.UtcNow.ToString("O"), NotificationKinds = new() { [NotificationKinds.Bills] = false } });
        Assert.DoesNotContain(quiet, n => n.Kind is NotificationKinds.Backup or NotificationKinds.Bills);

        // Dismissing one occurrence hides only that one.
        var rent = notes.Single(n => n.Title == "Rent is overdue");
        await svc.State.DismissAsync(rent.Key);
        var after = await svc.BuildAsync(ProfileScope.Single(me.Id), s);
        Assert.DoesNotContain(after, n => n.Key == rent.Key);
        Assert.Contains(after, n => n.Title.StartsWith("Internet due", StringComparison.Ordinal));
        Assert.Equal(new DateOnly(2026, 2, 28), NotificationService.NextDue(new DateOnly(2026, 2, 10), 31));
        Assert.Equal(new DateOnly(2026, 3, 5), NotificationService.NextDue(new DateOnly(2026, 2, 10), 5));
    }
}
