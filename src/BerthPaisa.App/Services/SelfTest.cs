// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Text;
using BerthPaisa.Application.Documents;
using BerthPaisa.Application.Ledger;
using BerthPaisa.Application.Security;
using BerthPaisa.Application.Workspaces;
using BerthPaisa.Branding;
using BerthPaisa.Domain.Ledger;
using BerthPaisa.Infrastructure.Diagnostics;
using BerthPaisa.Infrastructure.Persistence;
using BerthPaisa.Infrastructure.Persistence.Repositories;
using BerthPaisa.Infrastructure.Workspaces;

namespace BerthPaisa.App.Services;

/// <summary>
/// Installation self-test, used by build/verify-install.ps1 against the installed binary:
///   BerthPaisa.exe --self-test &lt;empty-or-selftest-dir&gt; write   creates an encrypted test workspace with a transaction and a document
///   BerthPaisa.exe --self-test &lt;same-dir&gt; read                   reopens it in a new process and checks everything is intact
/// It only ever touches the directory given (which must be empty or a previous self-test directory), never the user's data folder.
/// Results are written to &lt;dir&gt;/selftest-result.txt; the exit code is 0 on success.
/// </summary>
internal static class SelfTest
{
    private const string Password = "self-test password (not a real workspace)";
    private const string Marker = "selftest.marker";

    public static int Run(string dir, string phase)
    {
        var result = new StringBuilder().AppendLine($"{Brand.AppName} {Brand.Version} self-test, phase {phase}");
        int code;
        try
        {
            Directory.CreateDirectory(dir);
            var marker = Path.Combine(dir, Marker);
            if (!File.Exists(marker))
            {
                if (Directory.EnumerateFileSystemEntries(dir).Any()) throw new InvalidOperationException("The self-test directory must be empty.");
                File.WriteAllText(marker, "BerthPaisa self-test data. Safe to delete.");
            }
            var log = new AppLog(Path.Combine(dir, "logs"));
            var store = new WorkspaceStore(dir, new NoDeviceKeyProtector(), log);
            code = (phase switch
            {
                "write" => WriteAsync(store, result),
                "read" => ReadAsync(store, result),
                _ => throw new ArgumentException("Phase must be write or read."),
            }).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            result.AppendLine($"FAILED: {ex.GetType().Name}: {ex.Message}");
            code = 1;
        }
        result.AppendLine(code == 0 ? "RESULT: PASS" : "RESULT: FAIL");
        try { File.WriteAllText(Path.Combine(dir, "selftest-result.txt"), result.ToString()); } catch (IOException) { }
        return code;
    }

    private static async Task<int> WriteAsync(WorkspaceStore store, StringBuilder r)
    {
        if (store.List().Count > 0) throw new InvalidOperationException("A self-test workspace already exists here; run the read phase.");
        var created = store.Create("Self-test", Password);
        using var s = await store.UnlockAsync(created.Workspace.Id, UnlockMethod.Password, Password);
        var ledger = new LedgerService(new SqliteLedgerStore(s), () => DateOnly.FromDateTime(DateTime.Today));
        var me = await ledger.EnsurePrimaryProfileAsync();
        var acct = await ledger.CreateAccountAsync(me.Id, "Self-test checking", AccountType.Checking, 100m, new DateOnly(2026, 1, 1));
        await ledger.SaveAsync(new TransactionDraft { AccountId = acct.Id, Date = new DateOnly(2026, 1, 2), Amount = -12.34m, Payee = "Self-test payee" });
        var docs = new DocumentService(ledger.Store, new SqliteAttachmentStore(s));
        await docs.AddAsync(me.Id, "selftest.txt", Encoding.UTF8.GetBytes("self-test document"));
        var integrity = await s.CheckIntegrityAsync();
        r.AppendLine($"Created workspace, schema v{integrity.SchemaVersion}, integrity {(integrity.Healthy ? "ok" : "FAILED")}");
        var raw = string.Concat(new[] { s.Paths.Database, s.Paths.Database + "-wal" }.Where(File.Exists)
            .Select(p => { using var fs = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite); using var ms = new MemoryStream(); fs.CopyTo(ms); return Encoding.Latin1.GetString(ms.ToArray()); }));
        var leaked = raw.Contains("Self-test payee", StringComparison.Ordinal);
        r.AppendLine($"Plaintext payee found on disk: {leaked}");
        return integrity.Healthy && !leaked ? 0 : 1;
    }

    private static async Task<int> ReadAsync(WorkspaceStore store, StringBuilder r)
    {
        var ws = store.List().SingleOrDefault() ?? throw new InvalidOperationException("No self-test workspace found; run the write phase first.");
        try
        {
            await store.UnlockAsync(ws.Id, UnlockMethod.Password, "wrong password for the self-test");
            r.AppendLine("Wrong password was ACCEPTED");
            return 1;
        }
        catch (UnlockFailedException) { r.AppendLine("Wrong password rejected: yes"); }
        using var s = await store.UnlockAsync(ws.Id, UnlockMethod.Password, Password);
        var ledgerStore = new SqliteLedgerStore(s);
        var me = (await ledgerStore.ProfilesAsync()).Single();
        var rows = (await ledgerStore.QueryAsync(new TransactionQuery { Scope = ProfileScope.Single(me.Id) })).Rows;
        var balance = (await ledgerStore.BalancesAsync(ProfileScope.Single(me.Id), new DateOnly(2026, 12, 31))).Single().Balance;
        var docs = new SqliteAttachmentStore(s);
        var doc = (await docs.ListAsync(ProfileScope.Single(me.Id))).Single();
        var content = Encoding.UTF8.GetString(await docs.ReadAsync(doc.Id));
        var integrity = await s.CheckIntegrityAsync();
        var findings = await LedgerIntegrity.RunAsync(s);
        var ok = rows.Count == 1 && rows[0].Payee == "Self-test payee" && balance == 87.66m && content == "self-test document" && integrity.Healthy && findings.Count == 0;
        r.AppendLine($"Transactions: {rows.Count}; balance {balance}; document ok: {content == "self-test document"}; integrity {(integrity.Healthy ? "ok" : "FAILED")}; ledger findings {findings.Count}");
        return ok ? 0 : 1;
    }
}
