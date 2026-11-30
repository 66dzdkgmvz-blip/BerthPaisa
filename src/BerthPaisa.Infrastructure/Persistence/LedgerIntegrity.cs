// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using BerthPaisa.Infrastructure.Workspaces;
using Dapper;

namespace BerthPaisa.Infrastructure.Persistence;

public sealed record IntegrityFinding(string Check, int Count, string Description);

/// <summary>
/// Accounting-level consistency checks on top of SQLite's page and foreign-key checks. Read-only; findings are counts
/// and descriptions only (no amounts or names), so they are safe to show and to include in a diagnostics export.
/// </summary>
public static class LedgerIntegrity
{
    private static readonly (string Check, string Description, string Sql)[] Checks =
    [
        ("transfer-legs", "Transfers without exactly two legs that cancel out",
            """
            SELECT count(*) FROM (SELECT transfer_group_id FROM transactions WHERE transfer_group_id IS NOT NULL AND deleted_utc IS NULL
            GROUP BY transfer_group_id HAVING count(*) <> 2 OR sum(amount_minor) <> 0)
            """),
        ("split-sums", "Transactions whose lines don't add up to the amount",
            """
            SELECT count(*) FROM transactions t WHERE t.deleted_utc IS NULL
              AND t.amount_minor <> (SELECT coalesce(sum(s.amount_minor), 0) FROM splits s WHERE s.transaction_id = t.id)
            """),
        ("profile-mismatch", "Transactions whose profile differs from their account's profile",
            "SELECT count(*) FROM transactions t JOIN accounts a ON a.id = t.account_id WHERE t.profile_id <> a.profile_id"),
        ("category-profile", "Lines using another profile's category",
            """
            SELECT count(*) FROM splits s JOIN transactions t ON t.id = s.transaction_id JOIN categories c ON c.id = s.category_id
            WHERE c.profile_id <> t.profile_id
            """),
        ("over-reimbursed", "Shared items that received more reimbursement than the share owed",
            """
            SELECT count(*) FROM (SELECT s.id FROM splits s JOIN reimbursement_allocations ra ON ra.split_id = s.id
              JOIN transactions r ON r.id = ra.reimbursement_txn_id WHERE r.deleted_utc IS NULL AND s.owner = 'other'
              GROUP BY s.id HAVING sum(ra.amount_minor) > -min(s.amount_minor))
            """),
        ("transfer-categories", "Transfers that carry a category",
            "SELECT count(*) FROM splits s JOIN transactions t ON t.id = s.transaction_id WHERE t.kind = 'transfer' AND s.category_id IS NOT NULL"),
    ];

    public static Task<IReadOnlyList<IntegrityFinding>> RunAsync(WorkspaceSession session) =>
        session.RunAsync<IReadOnlyList<IntegrityFinding>>(c =>
        {
            var findings = new List<IntegrityFinding>();
            foreach (var (check, description, sql) in Checks)
            {
                var n = c.ExecuteScalar<long>(sql);
                if (n > 0) findings.Add(new IntegrityFinding(check, (int)n, description));
            }
            var ids = c.Query<string>("SELECT id FROM attachments").Select(i => Guid.Parse(i).ToString("N") + ".bin").ToHashSet(StringComparer.OrdinalIgnoreCase);
            var files = Directory.Exists(session.Paths.Attachments)
                ? Directory.EnumerateFiles(session.Paths.Attachments, "*.bin").Select(Path.GetFileName).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase)
                : [];
            var missing = ids.Count(i => !files.Contains(i));
            if (missing > 0) findings.Add(new IntegrityFinding("attachment-missing", missing, "Documents whose encrypted file is missing (restore from a backup)"));
            var orphans = files.Count(f => !ids.Contains(f));
            if (orphans > 0) findings.Add(new IntegrityFinding("attachment-orphan", orphans, "Encrypted document files not referenced by any record (safe to ignore)"));
            return findings;
        });
}
