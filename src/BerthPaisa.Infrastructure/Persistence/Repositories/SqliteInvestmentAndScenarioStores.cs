// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Globalization;
using System.Text.Json;
using BerthPaisa.Application.Investments;
using BerthPaisa.Application.Ledger;
using BerthPaisa.Application.Scenarios;
using BerthPaisa.Domain.Investments;
using BerthPaisa.Domain.Scenarios;
using BerthPaisa.Infrastructure.Workspaces;
using Dapper;
using static BerthPaisa.Infrastructure.Persistence.Db;

namespace BerthPaisa.Infrastructure.Persistence.Repositories;

public sealed class SqliteInvestmentStore : IInvestmentStore
{
    private readonly WorkspaceSession _s;

    public SqliteInvestmentStore(WorkspaceSession session)
    {
        Init();
        _s = session;
    }

    private sealed class SecRow
    {
        public string Id { get; set; } = "";
        public string? Symbol { get; set; }
        public string Name { get; set; } = "";
        public string AssetClass { get; set; } = "";
        public string Currency { get; set; } = "USD";
        public long Watch { get; set; }
        public Security ToDomain() => new(G(Id), Symbol, Name, Enum.Parse<AssetClass>(AssetClass), Currency);
    }

    public Task<IReadOnlyList<Security>> SecuritiesAsync() =>
        _s.RunAsync<IReadOnlyList<Security>>(c => c.Query<SecRow>("SELECT * FROM securities ORDER BY coalesce(symbol, name)").Select(r => r.ToDomain()).ToList());

    public Task<IReadOnlyList<(Security Security, bool Watch)>> WatchlistAsync() =>
        _s.RunAsync<IReadOnlyList<(Security, bool)>>(c => c.Query<SecRow>("SELECT * FROM securities WHERE watch = 1 ORDER BY coalesce(symbol, name)").Select(r => (r.ToDomain(), true)).ToList());

    public Task SaveSecurityAsync(Security s, bool? watch = null) =>
        _s.RunAsync(c => c.Execute("""
            INSERT INTO securities(id, symbol, name, asset_class, currency, watch, created_utc) VALUES (@id, @sym, @name, @cls, @cur, @watch, @now)
            ON CONFLICT(id) DO UPDATE SET symbol = excluded.symbol, name = excluded.name, asset_class = excluded.asset_class, currency = excluded.currency,
              watch = CASE WHEN @setWatch = 1 THEN excluded.watch ELSE securities.watch END
            """, new { id = G(s.Id), sym = s.Symbol?.ToUpperInvariant(), name = s.Name, cls = s.AssetClass.ToString(), cur = s.Currency, watch = watch == true ? 1 : 0, setWatch = watch is null ? 0 : 1, now = Now() }));

    private sealed class TxRow
    {
        public string Id { get; set; } = "";
        public string AccountId { get; set; } = "";
        public string? SecurityId { get; set; }
        public string Date { get; set; } = "";
        public string Type { get; set; } = "";
        public string Quantity { get; set; } = "0";
        public string Price { get; set; } = "0";
        public long AmountMinor { get; set; }
        public long FeesMinor { get; set; }
        public string? AcquiredOn { get; set; }
        public string? PicksJson { get; set; }
        public string? Notes { get; set; }
    }

    public Task<IReadOnlyList<InvestmentTxn>> TransactionsAsync(IReadOnlyList<Guid> accountIds) =>
        _s.RunAsync<IReadOnlyList<InvestmentTxn>>(c => c.Query<TxRow>(
                "SELECT * FROM investment_txns WHERE deleted_utc IS NULL AND account_id IN @ids ORDER BY date, created_utc", new { ids = Ids(accountIds) })
            .Select(r => new InvestmentTxn(G(r.Id), G(r.AccountId), GN(r.SecurityId), D(r.Date), Enum.Parse<InvestmentTxnType>(r.Type), Dec(r.Quantity), Dec(r.Price),
                M(r.AmountMinor), M(r.FeesMinor), DN(r.AcquiredOn), r.PicksJson is null ? null : JsonSerializer.Deserialize<List<LotPick>>(r.PicksJson), r.Notes)).ToList());

    public Task SaveTransactionAsync(InvestmentTxn t) =>
        _s.TransactAsync((c, tx) =>
        {
            c.Execute("""
                INSERT INTO investment_txns(id, account_id, security_id, date, type, quantity, price, amount_minor, fees_minor, acquired_on, picks_json, notes, created_utc)
                VALUES (@id, @acc, @sec, @date, @type, @qty, @price, @amt, @fees, @acq, @picks, @notes, @now)
                ON CONFLICT(id) DO UPDATE SET security_id = excluded.security_id, date = excluded.date, type = excluded.type, quantity = excluded.quantity, price = excluded.price,
                  amount_minor = excluded.amount_minor, fees_minor = excluded.fees_minor, acquired_on = excluded.acquired_on, picks_json = excluded.picks_json, notes = excluded.notes
                """, new
            {
                id = G(t.Id), acc = G(t.AccountId), sec = GN(t.SecurityId), date = D(t.Date), type = t.Type.ToString(), qty = Dec(t.Quantity), price = Dec(t.Price),
                amt = M(t.Amount), fees = M(t.Fees), acq = DN(t.AcquiredOn), picks = t.Picks is null ? null : JsonSerializer.Serialize(t.Picks), notes = t.Notes, now = Now(),
            }, tx);
            SqliteLedgerStore.Audit(c, tx, null, "investment", t.Id.ToString(), "update", $"Investment {t.Type} saved");
            return true;
        });

    public Task DeleteTransactionAsync(Guid id) =>
        _s.TransactAsync((c, tx) =>
        {
            c.Execute("UPDATE investment_txns SET deleted_utc = @now WHERE id = @id", new { id = G(id), now = Now() }, tx);
            SqliteLedgerStore.Audit(c, tx, null, "investment", id.ToString(), "delete", "Investment transaction deleted");
            return true;
        });

    public Task<IReadOnlyList<PricePoint>> PricesAsync(Guid securityId, int limit = 400) =>
        _s.RunAsync<IReadOnlyList<PricePoint>>(c => c.Query<(string Sid, string Date, string Price, string Source, string Retrieved)>(
                "SELECT security_id, date, price, source, retrieved_utc FROM security_prices WHERE security_id = @s ORDER BY date DESC LIMIT @limit", new { s = G(securityId), limit })
            .Select(r => new PricePoint(G(r.Sid), D(r.Date), Dec(r.Price), r.Source, DateTimeOffset.Parse(r.Retrieved, CultureInfo.InvariantCulture))).Reverse().ToList());

    public Task<IReadOnlyDictionary<Guid, PricePoint>> LatestPricesAsync() =>
        _s.RunAsync<IReadOnlyDictionary<Guid, PricePoint>>(c => c.Query<(string Sid, string Date, string Price, string Source, string Retrieved)>("""
                SELECT p.security_id, p.date, p.price, p.source, p.retrieved_utc FROM security_prices p
                WHERE p.date = (SELECT max(date) FROM security_prices x WHERE x.security_id = p.security_id)
                ORDER BY CASE p.source WHEN 'manual' THEN 0 ELSE 1 END
                """)
            .GroupBy(r => r.Sid).ToDictionary(g => G(g.Key), g =>
            {
                var r = g.First();   // manual entry wins on the same date
                return new PricePoint(G(r.Sid), D(r.Date), Dec(r.Price), r.Source, DateTimeOffset.Parse(r.Retrieved, CultureInfo.InvariantCulture));
            }));

    public Task SavePriceAsync(PricePoint p) =>
        _s.RunAsync(c => c.Execute("""
            INSERT INTO security_prices(security_id, date, price, source, retrieved_utc) VALUES (@s, @d, @p, @src, @r)
            ON CONFLICT(security_id, date, source) DO UPDATE SET price = excluded.price, retrieved_utc = excluded.retrieved_utc
            """, new { s = G(p.SecurityId), d = D(p.Date), p = Dec(p.Price), src = p.Source, r = p.RetrievedUtc.ToString("O") }));
}

public sealed class SqliteScenarioStore : IScenarioStore
{
    private readonly WorkspaceSession _s;
    private static JsonSerializerOptions Json => ScenarioService.Json;

    public SqliteScenarioStore(WorkspaceSession session)
    {
        Init();
        _s = session;
    }

    private sealed class Row
    {
        public string Id { get; set; } = "";
        public string ProfileId { get; set; } = "";
        public string Name { get; set; } = "";
        public string? Description { get; set; }
        public string Status { get; set; } = "active";
        public string StartJson { get; set; } = "";
        public string AssumptionsJson { get; set; } = "";
        public string EventsJson { get; set; } = "[]";
        public string GoalAdjustmentsJson { get; set; } = "[]";
        public string CreatedUtc { get; set; } = "";
        public string UpdatedUtc { get; set; } = "";
    }

    public Task<IReadOnlyList<Scenario>> ScenariosAsync(ProfileScope scope, bool includeArchived = false) =>
        _s.RunAsync<IReadOnlyList<Scenario>>(c => c.Query<Row>("SELECT * FROM scenarios WHERE profile_id IN @ids" + (includeArchived ? "" : " AND status = 'active'") + " ORDER BY created_utc",
                new { ids = Ids(scope.ProfileIds) })
            .Select(r => new Scenario(G(r.Id), G(r.ProfileId), r.Name, r.Description, r.Status == "archived",
                JsonSerializer.Deserialize<ScenarioStart>(r.StartJson, Json)!, JsonSerializer.Deserialize<ScenarioAssumptions>(r.AssumptionsJson, Json)!,
                JsonSerializer.Deserialize<List<LifeEvent>>(r.EventsJson, Json) ?? [], JsonSerializer.Deserialize<List<GoalAdjustment>>(r.GoalAdjustmentsJson, Json) ?? [],
                DateTimeOffset.Parse(r.CreatedUtc, CultureInfo.InvariantCulture), DateTimeOffset.Parse(r.UpdatedUtc, CultureInfo.InvariantCulture))).ToList());

    public Task SaveAsync(Scenario s) =>
        _s.RunAsync(c => c.Execute("""
            INSERT INTO scenarios(id, profile_id, name, description, status, start_json, assumptions_json, events_json, goal_adjustments_json, created_utc, updated_utc)
            VALUES (@id, @pid, @name, @desc, @status, @start, @a, @e, @g, @created, @updated)
            ON CONFLICT(id) DO UPDATE SET name = excluded.name, description = excluded.description, status = excluded.status, start_json = excluded.start_json,
              assumptions_json = excluded.assumptions_json, events_json = excluded.events_json, goal_adjustments_json = excluded.goal_adjustments_json, updated_utc = excluded.updated_utc
            """, new
        {
            id = G(s.Id), pid = G(s.ProfileId), name = s.Name, desc = s.Description, status = s.IsArchived ? "archived" : "active",
            start = JsonSerializer.Serialize(s.Start, Json), a = JsonSerializer.Serialize(s.Assumptions, Json), e = JsonSerializer.Serialize(s.Events, Json),
            g = JsonSerializer.Serialize(s.GoalAdjustments, Json), created = s.CreatedUtc.ToString("O"), updated = s.UpdatedUtc.ToString("O"),
        }));

    public Task DeleteAsync(Guid id) => _s.RunAsync(c => c.Execute("DELETE FROM scenarios WHERE id = @id", new { id = G(id) }));

    public Task AddRunAsync(ScenarioRun r) =>
        _s.RunAsync(c => c.Execute("""
            INSERT INTO scenario_results(id, scenario_id, calc_version, inputs_json, summary_json, label, created_utc) VALUES (@id, @s, @v, @i, @sum, @l, @t)
            """, new { id = G(r.Id), s = G(r.ScenarioId), v = r.CalcVersion, i = r.InputsJson, sum = r.SummaryJson, l = r.Label, t = r.CreatedUtc.ToString("O") }));

    public Task<IReadOnlyList<ScenarioRun>> RunsAsync(Guid scenarioId) =>
        _s.RunAsync<IReadOnlyList<ScenarioRun>>(c => c.Query<(string Id, string Sid, string V, string I, string S, string? L, string T)>(
                "SELECT id, scenario_id, calc_version, inputs_json, summary_json, label, created_utc FROM scenario_results WHERE scenario_id = @s ORDER BY created_utc DESC", new { s = G(scenarioId) })
            .Select(r => new ScenarioRun(G(r.Id), G(r.Sid), r.V, r.I, r.S, r.L, DateTimeOffset.Parse(r.T, CultureInfo.InvariantCulture))).ToList());
}
