// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Globalization;
using BerthPaisa.Application.Import;
using BerthPaisa.Application.Ledger;
using BerthPaisa.Domain.Import;
using BerthPaisa.Domain.Ledger;
using BerthPaisa.Infrastructure.Workspaces;
using Dapper;
using static BerthPaisa.Infrastructure.Persistence.Db;

namespace BerthPaisa.Infrastructure.Persistence.Repositories;

public sealed class SqliteImportStore : IImportStore
{
    private readonly WorkspaceSession _s;

    public SqliteImportStore(WorkspaceSession session)
    {
        Init();
        _s = session;
    }

    public Task<IReadOnlyList<ExistingRow>> ExistingRowsAsync(Guid accountId, DateOnly from, DateOnly to) =>
        _s.RunAsync<IReadOnlyList<ExistingRow>>(c => c.Query<(string Date, long Amount, string? Payee)>(
                "SELECT date, amount_minor, payee FROM transactions WHERE account_id = @a AND deleted_utc IS NULL AND date >= @from AND date <= @to",
                new { a = G(accountId), from = D(from), to = D(to) })
            .Select(r => new ExistingRow(D(r.Date), M(r.Amount), r.Payee)).ToList());

    public Task CommitAsync(ImportBatchRecord b, IReadOnlyList<(Transaction Transaction, string Fingerprint)> rows) =>
        _s.TransactAsync((c, tx) =>
        {
            c.Execute("""
                INSERT INTO import_batches(id, profile_id, account_id, file_name, file_sha256, format, total_rows, imported_rows, skipped_duplicates, skipped_errors, mapping_json, created_utc)
                VALUES (@id, @pid, @acc, @name, @sha, @fmt, @total, @imported, @dups, @errs, @map, @now)
                """, new
            {
                id = G(b.Id), pid = G(b.ProfileId), acc = G(b.AccountId), name = b.FileName, sha = b.FileSha256, fmt = b.Format, total = b.TotalRows,
                imported = b.ImportedRows, dups = b.SkippedDuplicates, errs = b.SkippedErrors, map = b.MappingJson, now = Now(),
            }, tx);
            foreach (var (t, fp) in rows)
            {
                if (t.ImportBatchId != b.Id || t.ProfileId != b.ProfileId || t.AccountId != b.AccountId)
                    throw new InvalidOperationException("Imported rows must belong to the batch's account.");
                SqliteLedgerStore.InsertCore(c, tx, t, fp);
            }
            SqliteLedgerStore.Audit(c, tx, b.ProfileId, "import", b.Id.ToString(), "create", $"Imported {rows.Count} transaction(s) from {b.Format.ToUpperInvariant()}");
            return true;
        });

    private sealed class BatchRow
    {
        public string Id { get; set; } = "";
        public string ProfileId { get; set; } = "";
        public string AccountId { get; set; } = "";
        public string AccountName { get; set; } = "";
        public string FileName { get; set; } = "";
        public string Format { get; set; } = "";
        public long TotalRows { get; set; }
        public long ImportedRows { get; set; }
        public long SkippedDuplicates { get; set; }
        public long SkippedErrors { get; set; }
        public string CreatedUtc { get; set; } = "";
        public string? RolledBackUtc { get; set; }
        public long ActiveRows { get; set; }
        public long EditedRows { get; set; }

        public ImportBatch ToDomain() => new(G(Id), G(ProfileId), G(AccountId), AccountName, FileName, Format, (int)TotalRows, (int)ImportedRows,
            (int)SkippedDuplicates, (int)SkippedErrors, DateTimeOffset.Parse(CreatedUtc, CultureInfo.InvariantCulture),
            RolledBackUtc is null ? null : DateTimeOffset.Parse(RolledBackUtc, CultureInfo.InvariantCulture), (int)ActiveRows, (int)EditedRows);
    }

    private const string BatchSelect = """
        SELECT b.id, b.profile_id, b.account_id, a.name AS account_name, b.file_name, b.format, b.total_rows, b.imported_rows, b.skipped_duplicates,
               b.skipped_errors, b.created_utc, b.rolled_back_utc,
               (SELECT count(*) FROM transactions t WHERE t.import_batch_id = b.id AND t.deleted_utc IS NULL) AS active_rows,
               (SELECT count(*) FROM transactions t WHERE t.import_batch_id = b.id AND t.deleted_utc IS NULL AND t.updated_utc <> t.created_utc) AS edited_rows
        FROM import_batches b JOIN accounts a ON a.id = b.account_id
        """;

    public Task<IReadOnlyList<ImportBatch>> BatchesAsync(ProfileScope scope) =>
        _s.RunAsync<IReadOnlyList<ImportBatch>>(c => c.Query<BatchRow>(BatchSelect + " WHERE b.profile_id IN @ids ORDER BY b.created_utc DESC", new { ids = Ids(scope.ProfileIds) })
            .Select(r => r.ToDomain()).ToList());

    public Task<ImportBatch?> BatchAsync(Guid id) =>
        _s.RunAsync(c => c.QueryFirstOrDefault<BatchRow>(BatchSelect + " WHERE b.id = @id", new { id = G(id) })?.ToDomain());

    public Task<int> RollbackAsync(Guid batchId) =>
        _s.TransactAsync((c, tx) =>
        {
            var b = c.QueryFirstOrDefault<(string ProfileId, string? RolledBack)>("SELECT profile_id, rolled_back_utc FROM import_batches WHERE id = @id", new { id = G(batchId) }, tx);
            if (b.ProfileId is null) throw new ValidationException(["That import no longer exists."]);
            if (b.RolledBack is not null) throw new ValidationException(["That import was already undone."]);
            var now = Now();
            var n = c.Execute("UPDATE transactions SET deleted_utc = @now WHERE import_batch_id = @id AND deleted_utc IS NULL", new { id = G(batchId), now }, tx);
            c.Execute("UPDATE import_batches SET rolled_back_utc = @now WHERE id = @id", new { id = G(batchId), now }, tx);
            SqliteLedgerStore.Audit(c, tx, G(b.ProfileId), "import", batchId.ToString(), "delete", $"Import undone; {n} transaction(s) removed");
            return n;
        });

    public Task<DateTimeOffset?> LastImportOfFileAsync(Guid accountId, string sha256) =>
        _s.RunAsync(c =>
        {
            var s = c.QueryFirstOrDefault<string>("SELECT max(created_utc) FROM import_batches WHERE account_id = @a AND file_sha256 = @sha AND rolled_back_utc IS NULL",
                new { a = G(accountId), sha = sha256 });
            return s is null ? (DateTimeOffset?)null : DateTimeOffset.Parse(s, CultureInfo.InvariantCulture);
        });
}
