// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Diagnostics;
using System.Text.Json;
using BerthPaisa.Application.Import;
using BerthPaisa.Application.Ledger;
using BerthPaisa.Application.Workspaces;
using BerthPaisa.Domain.Import;
using BerthPaisa.Domain.Ledger;
using BerthPaisa.Infrastructure.Persistence.Repositories;
using BerthPaisa.Infrastructure.Tests.Ledger;

namespace BerthPaisa.Infrastructure.Tests.Performance;

/// <summary>
/// Measures the plan's performance targets on a 50,000-transaction workspace (IMPLEMENTATION_PLAN.md, "Performance targets").
/// Targets: first page &lt; 150 ms, dashboard aggregates &lt; 300 ms, 10,000-row import plan &lt; 5 s, unlock &lt; 1.5 s.
/// Assertions allow 3× the target so slower machines don't fail spuriously; the measured numbers are written to
/// perf-results.json next to the test binary and recorded in docs/TESTING.md.
/// </summary>
public class PerformanceBenchmarkTests
{
    private static double Median(IEnumerable<double> xs) { var a = xs.Order().ToArray(); return a[a.Length / 2]; }

    private static async Task<double> TimeAsync(Func<Task> f, int runs = 5)
    {
        await f();   // warm-up (page cache, prepared statements)
        var times = new List<double>();
        for (var i = 0; i < runs; i++)
        {
            var sw = Stopwatch.StartNew();
            await f();
            times.Add(sw.Elapsed.TotalMilliseconds);
        }
        return Median(times);
    }

    [Fact]
    public async Task Fifty_thousand_transactions_meet_the_query_targets()
    {
        await using var f = await LedgerFixture.CreateAsync();
        var (me, checking, card) = await f.BasicAsync();
        var cats = (await f.Store.CategoriesAsync(ProfileScope.Single(me.Id))).Where(c => c.Kind == CategoryKind.Expense).Select(c => c.Id).ToList();
        var salary = await f.CategoryIdAsync(me.Id, "Salary & wages");
        var rng = new Random(42);
        var start = new DateOnly(2021, 1, 1);
        const int n = 50_000;

        var seed = Stopwatch.StartNew();
        await f.Session.TransactAsync((c, tx) =>
        {
            for (var i = 0; i < n; i++)
            {
                var date = start.AddDays(rng.Next(0, 5 * 365));
                var income = i % 25 == 0;
                var amount = income ? 2500m : -Math.Round((decimal)(rng.NextDouble() * 200 + 1), 2);
                var acct = income || i % 3 != 0 ? checking.Id : card.Id;
                var t = new Transaction(Guid.CreateVersion7(), me.Id, acct, date, amount, "USD", $"Merchant {rng.Next(0, 800)}", i % 7 == 0 ? "memo text" : null,
                    TransactionKind.Standard, TransactionStatus.Cleared, [new Split(Guid.CreateVersion7(), income ? salary : cats[rng.Next(cats.Count)], amount)]);
                SqliteLedgerStore.InsertCore(c, tx, t, null);
            }
            return true;
        });
        seed.Stop();
        var scope = ProfileScope.Single(me.Id);
        Assert.Equal(n, (await f.Store.QueryAsync(new TransactionQuery { Scope = scope, Limit = 1 })).TotalCount);

        var firstPage = await TimeAsync(() => f.Store.QueryAsync(new TransactionQuery { Scope = scope, Limit = 200 }));
        var search = await TimeAsync(() => f.Store.QueryAsync(new TransactionQuery { Scope = scope, Text = "Merchant 42", Limit = 200 }));
        var monthFrom = new DateOnly(2025, 12, 1);
        var dashboard = await TimeAsync(async () =>
        {
            await f.Store.BalancesAsync(scope, new DateOnly(2025, 12, 31));
            await f.Store.FlowLinesAsync(scope, monthFrom, monthFrom.AddMonths(1).AddDays(-1));
            await f.Store.SpendingByCategoryAsync(scope, monthFrom, monthFrom.AddMonths(1).AddDays(-1), true);
            await f.Store.MonthlyFlowLinesAsync(scope, monthFrom.AddMonths(-11), monthFrom.AddMonths(1).AddDays(-1));
            await f.Store.TopPayeesAsync(scope, monthFrom, monthFrom.AddMonths(1).AddDays(-1), 5);
        });

        // Import planning: 10,000 rows against the 50,000-row account history.
        var rows = Enumerable.Range(0, 10_000).Select(i => (IReadOnlyList<string>)[start.AddDays(i % 1800).ToString("yyyy-MM-dd"), $"Import payee {i % 500}", (-(i % 300) - 1.25m).ToString(System.Globalization.CultureInfo.InvariantCulture)]).ToList();
        var table = new RawTable(["Date", "Description", "Amount"], rows);
        var import = new ImportService(f.Store, new SqliteImportStore(f.Session), _ => Task.CompletedTask);
        var sw = Stopwatch.StartNew();
        var plan = await import.PlanAsync(checking.Id, table, new ImportMapping(0, AmountMode.Signed, 2, null, null, 1, null, null, "yyyy-MM-dd"));
        var importMs = sw.Elapsed.TotalMilliseconds;
        Assert.Equal(10_000, plan.Rows.Count);

        // Unlock = Argon2id (64 MiB, t=3, p=2) + open + quick integrity check on the 50k-row database.
        var id = f.Session.Summary.Id;
        f.Session.Dispose();
        var unlockTimes = new List<double>();
        for (var i = 0; i < 3; i++)
        {
            sw.Restart();
            using var s = await f.Root.Store().UnlockAsync(id, UnlockMethod.Password, LedgerFixture.Password);
            unlockTimes.Add(sw.Elapsed.TotalMilliseconds);
        }
        var unlock = Median(unlockTimes);

        // The same on a typical small workspace (the KDF dominates; the startup integrity check grows with database size).
        using var smallRoot = new TempDataRoot();
        var small = smallRoot.Store().Create("Small", LedgerFixture.Password);
        var smallTimes = new List<double>();
        for (var i = 0; i < 3; i++)
        {
            sw.Restart();
            using var s = await smallRoot.Store().UnlockAsync(small.Workspace.Id, UnlockMethod.Password, LedgerFixture.Password);
            smallTimes.Add(sw.Elapsed.TotalMilliseconds);
        }
        var unlockSmall = Median(smallTimes);

        var results = new
        {
            transactions = n, seedMs = Math.Round(seed.Elapsed.TotalMilliseconds), firstPageMs = Math.Round(firstPage, 1), searchMs = Math.Round(search, 1),
            dashboardAggregatesMs = Math.Round(dashboard, 1), importPlan10kMs = Math.Round(importMs), unlockMs = Math.Round(unlock), unlockSmallWorkspaceMs = Math.Round(unlockSmall),
            machine = $"{Environment.ProcessorCount} logical CPUs, {System.Runtime.InteropServices.RuntimeInformation.OSDescription}",
            measuredUtc = DateTime.UtcNow,
        };
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "perf-results.json"), JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true }));
        TestContext.Current.SendDiagnosticMessage(JsonSerializer.Serialize(results));

        Assert.True(firstPage < 150 * 3, $"First page {firstPage:0} ms (target 150 ms)");
        Assert.True(dashboard < 300 * 3, $"Dashboard aggregates {dashboard:0} ms (target 300 ms)");
        Assert.True(importMs < 5000 * 3, $"Import plan {importMs:0} ms (target 5 s)");
        Assert.True(unlock < 1500 * 3, $"Unlock {unlock:0} ms (target 1.5 s)");
    }
}
