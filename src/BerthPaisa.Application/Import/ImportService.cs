// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Text.Json;
using BerthPaisa.Application.Ledger;
using BerthPaisa.Domain.Import;
using BerthPaisa.Domain.Ledger;

namespace BerthPaisa.Application.Import;

/// <summary>A file read by the spreadsheet reader. The name is display metadata only; it is never used as a path.</summary>
/// <param name="Statement">Set for PDF card statements: the parsed statement with its reconciliation checks.</param>
public sealed record ImportFile(string FileName, string Sha256, string Format, RawTable Table, ParsedStatement? Statement = null);

public sealed record ImportBatchRecord(Guid Id, Guid ProfileId, Guid AccountId, string FileName, string FileSha256, string Format,
    int TotalRows, int ImportedRows, int SkippedDuplicates, int SkippedErrors, string MappingJson);

public sealed record ImportBatch(Guid Id, Guid ProfileId, Guid AccountId, string AccountName, string FileName, string Format, int TotalRows, int ImportedRows,
    int SkippedDuplicates, int SkippedErrors, DateTimeOffset CreatedUtc, DateTimeOffset? RolledBackUtc, int ActiveRows, int EditedRows);

public sealed record ImportResult(ImportBatch Batch, int Imported, int SkippedDuplicates, int SkippedErrors, int Excluded);

/// <summary>Persistence port for imports. Commit and rollback are each a single database transaction.</summary>
public interface IImportStore
{
    Task<IReadOnlyList<ExistingRow>> ExistingRowsAsync(Guid accountId, DateOnly from, DateOnly to);
    Task CommitAsync(ImportBatchRecord batch, IReadOnlyList<(Transaction Transaction, string Fingerprint)> rows);
    Task<IReadOnlyList<ImportBatch>> BatchesAsync(ProfileScope scope);
    Task<ImportBatch?> BatchAsync(Guid id);
    /// <summary>Soft-deletes every live transaction of the batch and marks it rolled back. Returns the number removed.</summary>
    Task<int> RollbackAsync(Guid batchId);
    Task<DateTimeOffset?> LastImportOfFileAsync(Guid accountId, string sha256);
}

/// <summary>
/// Spreadsheet import: plan (validate + classify duplicates) → user review → commit (checkpoint, then one transaction) → history → rollback.
/// Nothing is written until <see cref="CommitAsync"/>; a failed commit writes nothing.
/// </summary>
public sealed class ImportService(ILedgerStore ledger, IImportStore store, Func<string, Task> createCheckpoint)
{
    private static readonly JsonSerializerOptions Json = new() { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    public IImportStore Store { get; } = store;

    public static string SerializeMapping(ImportMapping m) => JsonSerializer.Serialize(m, Json);

    public static ImportMapping? DeserializeMapping(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<ImportMapping>(json, Json); }
        catch (JsonException) { return null; }
    }

    public async Task<ImportPlan> PlanAsync(Guid accountId, RawTable table, ImportMapping mapping)
    {
        var account = await ledger.AccountAsync(accountId) ?? throw new ValidationException(["Choose the account to import into."]);
        ValidateMapping(table, mapping);
        // Compare against existing records in the file's date range (±7 days for the fuzzy window).
        var dates = table.Rows.Select(r => mapping.DateColumn < r.Count && ImportPlanner.TryParseDate(r[mapping.DateColumn], mapping.DateFormat, out var d) ? d : (DateOnly?)null)
            .Where(d => d is not null).Select(d => d!.Value).ToList();
        var existing = dates.Count == 0 ? [] : await Store.ExistingRowsAsync(account.Id, dates.Min().AddDays(-7), dates.Max().AddDays(7));
        var plan = ImportPlanner.Build(table, mapping, account.Id, existing, await CategoryLookupAsync(account.ProfileId));
        return await SuggestCategoriesAsync(plan, account.ProfileId);
    }

    /// <summary>
    /// Fills in a category for rows without one, from how the same payee was categorized before in this profile
    /// (only when at least 60% of that payee's history agrees). Shown in the preview, where the user can change it.
    /// </summary>
    private async Task<ImportPlan> SuggestCategoriesAsync(ImportPlan plan, Guid profileId)
    {
        if (!plan.Rows.Any(r => r.CategoryId is null && r.Status != ImportRowStatus.Error)) return plan;
        var scope = ProfileScope.Single(profileId);
        var history = await ledger.PayeeHistoryAsync(scope, 5000);
        if (history.Count == 0) return plan;
        var cats = await ledger.CategoriesAsync(scope);
        var byId = cats.ToDictionary(c => c.Id);
        string Name(Guid id) => byId[id].ParentId is Guid p && byId.TryGetValue(p, out var parent) ? $"{parent.Name} › {byId[id].Name}" : byId[id].Name;
        var today = DateOnly.FromDateTime(DateTime.Today);
        // Normalise the history once and compute each distinct payee once: an import has thousands of rows but few payees.
        var index = new Suggestions.HistoryIndex(history);
        var memo = new Dictionary<string, Suggestions.CategorySuggestion?>();
        return new ImportPlan(plan.Rows.Select(r =>
        {
            if (r.CategoryId is not null || r.Status == ImportRowStatus.Error) return r;
            var payeeKey = DuplicateDetection.NormalizePayee(r.Payee);
            if (!memo.TryGetValue(payeeKey, out var s)) memo[payeeKey] = s = Suggestions.SuggestCategory(r.Payee, index, today);
            if (s is null || s.Confidence < 0.6 || !byId.ContainsKey(s.CategoryId)) return r;
            return r with { CategoryId = s.CategoryId, CategoryText = Name(s.CategoryId), Message = string.Join(" ", new[] { r.Message, "Category suggested from your history." }.Where(m => !string.IsNullOrEmpty(m))) };
        }).ToList());
    }

    public static void ValidateMapping(RawTable table, ImportMapping m)
    {
        var e = new List<string>();
        bool Valid(int? c) => c is null || (c >= 0 && c < table.Headers.Count);
        if (!Valid(m.DateColumn)) e.Add("Choose the date column.");
        if (m.AmountMode == AmountMode.DebitCredit)
        {
            if (m.DebitColumn is null && m.CreditColumn is null) e.Add("Choose the debit and/or credit column.");
        }
        else if (m.AmountColumn is null) e.Add("Choose the amount column.");
        if (!Valid(m.AmountColumn) || !Valid(m.DebitColumn) || !Valid(m.CreditColumn) || !Valid(m.PayeeColumn) || !Valid(m.MemoColumn) || !Valid(m.CategoryColumn))
            e.Add("A mapped column is not in the file.");
        if (!ImportPlanner.DateFormats.Contains(m.DateFormat)) e.Add("Choose a supported date format.");
        if (e.Count > 0) throw new ValidationException(e);
    }

    /// <summary>Category names accepted in the file: the category name, or "Parent › Child", "Parent:Child", "Parent/Child".</summary>
    private async Task<IReadOnlyDictionary<string, Guid>> CategoryLookupAsync(Guid profileId)
    {
        var cats = await ledger.CategoriesAsync(ProfileScope.Single(profileId));
        var byId = cats.ToDictionary(c => c.Id);
        var map = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in cats.OrderBy(c => c.ParentId is null ? 0 : 1))
        {
            map.TryAdd(c.Name, c.Id);   // a top-level name wins over an identically named child
            if (c.ParentId is Guid p && byId.TryGetValue(p, out var parent))
                foreach (var sep in new[] { " › ", " > ", ":", "/", " - " }) map.TryAdd(parent.Name + sep + c.Name, c.Id);
        }
        return map;
    }

    /// <summary>
    /// Imports the rows the user kept. Every row is re-validated against the ledger rules, a verified checkpoint is created,
    /// and all rows plus the batch record are written in one transaction.
    /// </summary>
    public async Task<ImportResult> CommitAsync(Guid accountId, ImportFile file, ImportMapping mapping, IReadOnlyList<ImportRow> reviewed)
    {
        var account = await ledger.AccountAsync(accountId) ?? throw new ValidationException(["Choose the account to import into."]);
        if (account.IsArchived) throw new ValidationException(["This account is archived. Restore it before importing."]);
        var cats = (await ledger.CategoriesAsync(ProfileScope.Single(account.ProfileId), includeArchived: true)).Select(c => c.Id).ToHashSet();
        var batchId = Guid.CreateVersion7();
        var toInsert = new List<(Transaction, string)>();
        var errors = new List<string>();
        foreach (var r in reviewed.Where(r => r.Include && r.Status != ImportRowStatus.Error))
        {
            var category = r.CategoryId is Guid c && cats.Contains(c) ? c : (Guid?)null;
            var tx = new Transaction(Guid.CreateVersion7(), account.ProfileId, account.Id, r.Date!.Value, r.Amount!.Value, account.Currency,
                Clean(r.Payee), Clean(r.Memo), TransactionKind.Standard, TransactionStatus.Cleared, [new Split(Guid.CreateVersion7(), category, r.Amount.Value)],
                ImportBatchId: batchId);
            var e = TransactionRules.Validate(tx, account);
            if (e.Count > 0) errors.Add($"Row {r.RowNumber}: {string.Join(" ", e)}");
            toInsert.Add((tx, r.Fingerprint ?? DuplicateDetection.Fingerprint(account.Id, tx.Date, tx.Amount, tx.Payee)));
        }
        if (errors.Count > 0) throw new ValidationException(errors.Take(20).ToList());
        if (toInsert.Count == 0) throw new ValidationException(["No rows are selected for import."]);

        var duplicates = reviewed.Count(r => r.Status == ImportRowStatus.Duplicate && !r.Include);
        var errored = reviewed.Count(r => r.Status == ImportRowStatus.Error);
        var excluded = reviewed.Count(r => !r.Include && r.Status is ImportRowStatus.Ready or ImportRowStatus.PossibleDuplicate);
        var record = new ImportBatchRecord(batchId, account.ProfileId, account.Id, SafeName(file.FileName), file.Sha256, file.Format,
            reviewed.Count, toInsert.Count, duplicates, errored, SerializeMapping(mapping));

        await createCheckpoint("pre-import");
        await Store.CommitAsync(record, toInsert);
        var batch = await Store.BatchAsync(batchId) ?? throw new InvalidOperationException("The import batch was not recorded.");
        return new ImportResult(batch, toInsert.Count, duplicates, errored, excluded);
    }

    public Task<int> RollbackAsync(Guid batchId) => Store.RollbackAsync(batchId);

    /// <summary>File names are shown in history only; strip any path and control characters.</summary>
    public static string SafeName(string name)
    {
        var n = Path.GetFileName(name.Replace('\\', '/').Split('/').Last());
        n = new string(n.Where(ch => !char.IsControl(ch)).ToArray()).Trim();
        if (n.Length == 0) n = "import";
        return n.Length > 200 ? n[..200] : n;
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
