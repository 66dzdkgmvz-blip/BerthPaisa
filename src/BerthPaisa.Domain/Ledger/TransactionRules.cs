// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace BerthPaisa.Domain.Ledger;

public sealed class ValidationException(IReadOnlyList<string> errors) : Exception(string.Join(" ", errors))
{
    public IReadOnlyList<string> Errors { get; } = errors;
}

public static class TransactionRules
{
    public const int MaxPayeeLength = 200;
    public const int MaxMemoLength = 2000;

    public static IReadOnlyList<string> Validate(Transaction t, Account account)
    {
        var e = new List<string>();
        if (t.AccountId != account.Id) e.Add("The transaction does not belong to this account.");
        if (t.ProfileId != account.ProfileId) e.Add("The transaction's profile must match its account's profile.");
        if (t.Amount == 0 && t.Kind != TransactionKind.Adjustment) e.Add("Enter an amount other than zero.");
        if (decimal.Round(t.Amount, 2) != t.Amount) e.Add("Amounts can have at most two decimal places.");
        if (Math.Abs(t.Amount) >= 1_000_000_000m) e.Add("The amount is too large.");
        if (t.Payee?.Length > MaxPayeeLength) e.Add($"The payee can be at most {MaxPayeeLength} characters.");
        if (t.Memo?.Length > MaxMemoLength) e.Add($"The note can be at most {MaxMemoLength} characters.");
        if (t.Date.Year is < 1900 or > 2200) e.Add("The date is outside the supported range.");
        if (t.Splits.Count == 0) e.Add("A transaction needs at least one line.");
        if (t.Splits.Sum(s => s.Amount) != t.Amount) e.Add("Split lines must add up exactly to the transaction amount.");
        if (t.Splits.Any(s => s.Amount == 0) && t.Splits.Count > 1) e.Add("Remove split lines with a zero amount.");

        switch (t.Kind)
        {
            case TransactionKind.Transfer:
                if (t.TransferGroupId is null) e.Add("A transfer must be linked to its other account.");
                if (t.Splits.Any(s => s.CategoryId is not null || s.Owner != SplitOwner.Self)) e.Add("Transfers do not have categories or shared owners.");
                break;
            case TransactionKind.Reimbursement:
                if (t.Amount <= 0) e.Add("A reimbursement is money received, so it must be a positive amount.");
                if (t.CounterpartyId is null) e.Add("Choose who reimbursed you.");
                break;
            case TransactionKind.Standard:
                foreach (var s in t.Splits)
                {
                    if (s.Owner == SplitOwner.Other && s.CounterpartyId is null) e.Add("Choose who owes the shared portion.");
                    if (s.Owner == SplitOwner.Other && s.Amount > 0) e.Add("Someone else's share must be part of a purchase (an outflow).");
                    if (s.Owner == SplitOwner.Self && s.Reimbursement != ReimbursementStatus.None) e.Add("Only another person's share can be reimbursed.");
                }
                break;
        }
        return e;
    }

    public static void EnsureValid(Transaction t, Account account)
    {
        var e = Validate(t, account);
        if (e.Count > 0) throw new ValidationException(e);
    }

    /// <summary>Validates a transfer pair: equal and opposite amounts, different accounts, same group.</summary>
    public static IReadOnlyList<string> ValidateTransfer(Transaction from, Transaction to)
    {
        var e = new List<string>();
        if (from.AccountId == to.AccountId) e.Add("Choose two different accounts for a transfer.");
        if (from.Amount != -to.Amount) e.Add("Both sides of a transfer must have equal and opposite amounts.");
        if (from.TransferGroupId is null || from.TransferGroupId != to.TransferGroupId) e.Add("Transfer legs must share a transfer id.");
        if (from.Kind != TransactionKind.Transfer || to.Kind != TransactionKind.Transfer) e.Add("Both legs must be transfers.");
        return e;
    }
}

/// <summary>Detects likely duplicate transactions (manual entry and imports).</summary>
public static class DuplicateDetection
{
    /// <summary>
    /// Stable fingerprint of the economically identifying fields: account, date, amount, normalised payee.
    /// Used for exact duplicate detection on import (same row imported twice).
    /// </summary>
    public static string Fingerprint(Guid accountId, DateOnly date, decimal amount, string? payee)
    {
        var raw = string.Join('|', accountId.ToString("N"), date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            amount.ToString("0.00", CultureInfo.InvariantCulture), NormalizePayee(payee));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)))[..32];
    }

    public static string NormalizePayee(string? payee)
    {
        if (string.IsNullOrWhiteSpace(payee)) return "";
        var sb = new StringBuilder(payee.Length);
        foreach (var ch in payee.ToUpperInvariant())
            if (char.IsLetter(ch)) sb.Append(ch);   // strips store numbers, punctuation, card suffixes
            else if (sb.Length > 0 && sb[^1] != ' ') sb.Append(' ');
        return sb.ToString().Trim();
    }

    /// <summary>A looser "possible duplicate" check: same account and amount within ±window days and similar payee.</summary>
    public static bool IsPossibleDuplicate((DateOnly Date, decimal Amount, string? Payee) a, (DateOnly Date, decimal Amount, string? Payee) b, int windowDays = 3)
    {
        if (a.Amount != b.Amount) return false;
        if (Math.Abs(a.Date.DayNumber - b.Date.DayNumber) > windowDays) return false;
        var pa = NormalizePayee(a.Payee);
        var pb = NormalizePayee(b.Payee);
        if (pa.Length == 0 || pb.Length == 0) return true;
        return pa == pb || pa.StartsWith(pb, StringComparison.Ordinal) || pb.StartsWith(pa, StringComparison.Ordinal) || Similarity(pa, pb) >= 0.8;
    }

    /// <summary>Normalised Levenshtein similarity in [0,1].</summary>
    public static double Similarity(string a, string b)
    {
        if (a == b) return 1;
        if (a.Length == 0 || b.Length == 0) return 0;
        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) prev[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (var j = 1; j <= b.Length; j++)
                cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            (prev, cur) = (cur, prev);
        }
        return 1.0 - (double)prev[b.Length] / Math.Max(a.Length, b.Length);
    }
}

/// <summary>Local, explainable suggestions from the user's own history. Nothing leaves the device.</summary>
public static class Suggestions
{
    public sealed record History(string Payee, Guid? CategoryId, Guid AccountId, DateOnly Date);

    public sealed record CategorySuggestion(Guid CategoryId, double Confidence, int Evidence, string Reason);

    /// <summary>
    /// Suggests a category for a payee from past transactions with the same normalised payee,
    /// weighting recent use more heavily. Confidence = share of weighted evidence for the winning category.
    /// </summary>
    public static CategorySuggestion? SuggestCategory(string? payee, IEnumerable<History> history, DateOnly today) =>
        SuggestCategory(payee, new HistoryIndex(history), today);

    /// <summary>
    /// History with payees normalised once and grouped by normalised payee. Build it once when suggesting for many payees
    /// (e.g. an import); results are identical to the list overload.
    /// </summary>
    public sealed class HistoryIndex
    {
        internal readonly IReadOnlyList<(string Key, List<(int Order, History Entry)> Entries)> Groups;

        public HistoryIndex(IEnumerable<History> history) =>
            Groups = history.Select((h, i) => (Order: i, Entry: h))
                .Where(x => x.Entry.CategoryId is not null)
                .GroupBy(x => DuplicateDetection.NormalizePayee(x.Entry.Payee))
                .Select(g => (g.Key, g.ToList()))
                .ToList();
    }

    public static CategorySuggestion? SuggestCategory(string? payee, HistoryIndex index, DateOnly today)
    {
        var key = DuplicateDetection.NormalizePayee(payee);
        if (key.Length < 2) return null;
        // Restore the original history order so ties between categories resolve exactly as before.
        var matches = index.Groups
            .Where(g => g.Key == key || (g.Key.Length >= 4 && (g.Key.StartsWith(key, StringComparison.Ordinal) || key.StartsWith(g.Key, StringComparison.Ordinal))))
            .SelectMany(g => g.Entries).OrderBy(x => x.Order).Select(x => x.Entry)
            .ToList();
        if (matches.Count == 0) return null;
        double Weight(History h) => 1.0 / (1.0 + Math.Max(0, today.DayNumber - h.Date.DayNumber) / 180.0);
        var scored = matches.GroupBy(h => h.CategoryId!.Value)
            .Select(g => (Id: g.Key, Score: g.Sum(Weight), Count: g.Count()))
            .OrderByDescending(x => x.Score).ToList();
        var total = scored.Sum(x => x.Score);
        var best = scored[0];
        var confidence = Math.Round(best.Score / total, 2);
        return new CategorySuggestion(best.Id, confidence, best.Count,
            $"Used for this payee {best.Count} time{(best.Count == 1 ? "" : "s")}" + (scored.Count > 1 ? $"; {scored.Count - 1} other categor{(scored.Count == 2 ? "y" : "ies")} also used" : ""));
    }
}
