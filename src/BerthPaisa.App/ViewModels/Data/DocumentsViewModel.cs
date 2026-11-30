// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Globalization;
using BerthPaisa.App.Services;
using BerthPaisa.App.ViewModels.Settings;
using BerthPaisa.App.ViewModels.Shell;
using BerthPaisa.App.ViewModels.Transactions;
using BerthPaisa.Application.Documents;
using BerthPaisa.Domain.Ledger;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BerthPaisa.App.ViewModels.Data;

public sealed record DocumentRowVm(Attachment A, string ProfileName, bool ShowProfile)
{
    public string Name => A.FileName;
    public string Detail => string.Join(" · ", new[]
    {
        A.Extension.TrimStart('.').ToUpperInvariant(), Size(A.SizeBytes), A.CreatedUtc.LocalDateTime.ToString("MMM d, yyyy", CultureInfo.CurrentCulture),
        A.TaxYear is int y ? $"Tax year {y}" : null, ShowProfile ? ProfileName : null,
    }.Where(s => !string.IsNullOrEmpty(s)));
    public string LinkedTo => A.LinkedTo is null ? "" : "Linked to " + A.LinkedTo;
    public string Note => A.Note ?? "";
    public bool HasNote => A.Note is not null;

    private static string Size(long b) => b >= 1024 * 1024 ? $"{b / 1048576.0:0.0} MB" : $"{Math.Max(1, b / 1024)} KB";
}

/// <summary>Encrypted documents: statements, receipts, tax forms. Opening decrypts to a per-session folder that is wiped on lock.</summary>
public sealed partial class DocumentsViewModel : WorkspacePageViewModel
{
    public DocumentsViewModel(WorkspaceContext ctx, ShellViewModel shell) : base(ctx, shell) => _ = RefreshAsync();

    public override string Title => "Documents";

    [ObservableProperty] public partial IReadOnlyList<DocumentRowVm> Documents { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<string> Years { get; set; } = [];
    [ObservableProperty] public partial string? YearFilter { get; set; }
    [ObservableProperty] public partial string Search { get; set; } = "";
    [ObservableProperty] public partial bool IsEmpty { get; set; }
    [ObservableProperty] public partial string Summary { get; set; } = "";
    private IReadOnlyList<DocumentRowVm> _all = [];

    partial void OnYearFilterChanged(string? value) => Filter();
    partial void OnSearchChanged(string value) => Filter();

    protected override async Task LoadAsync()
    {
        var list = await Ctx.Documents.Store.ListAsync(Ctx.Scope);
        _all = list.Select(a => new DocumentRowVm(a, Ctx.ProfileName(a.ProfileId), Ctx.IsOverview)).ToList();
        Years = ["All years", .. list.Where(a => a.TaxYear is not null).Select(a => a.TaxYear!.Value).Distinct().OrderDescending().Select(y => y.ToString(CultureInfo.InvariantCulture))];
        YearFilter ??= Years[0];
        IsEmpty = _all.Count == 0;
        Filter();
    }

    private void Filter()
    {
        IEnumerable<DocumentRowVm> q = _all;
        if (YearFilter is { } y && int.TryParse(y, out var year)) q = q.Where(d => d.A.TaxYear == year);
        if (!string.IsNullOrWhiteSpace(Search))
            q = q.Where(d => d.Name.Contains(Search.Trim(), StringComparison.OrdinalIgnoreCase) || (d.A.Note?.Contains(Search.Trim(), StringComparison.OrdinalIgnoreCase) ?? false)
                             || (d.A.LinkedTo?.Contains(Search.Trim(), StringComparison.OrdinalIgnoreCase) ?? false));
        Documents = q.ToList();
        Summary = $"{Documents.Count} document(s) · {_all.Sum(d => d.A.SizeBytes) / 1048576.0:0.0} MB stored encrypted";
    }

    [RelayCommand]
    private async Task AddAsync()
    {
        var path = await Ctx.Main.Desktop.PickOpenFileAsync("Choose a document to store",
            new FileType("Documents", DocumentService.AllowedExtensions.Select(e => "*" + e).ToArray()));
        if (path is null) return;
        var accounts = (await Ctx.Store.AccountsAsync(ProfileScope(Ctx.WriteProfile.Id))).Select(a => new AccountOption(a.Id, a.Name, a.Type.DisplayName(), a.ProfileId, a.Type)).ToList();
        var dlg = new DocumentDialog(Path.GetFileName(path), Ctx.WriteProfile.Name, [new AccountOption(null, "Not linked", "", null, null), .. accounts], null);
        if (!await Ctx.Main.ShowDialogAsync(dlg)) return;
        try
        {
            var info = new FileInfo(path);
            if (info.Length > DocumentService.MaxBytes) { Ctx.Main.ShowToast("Attachments can be at most 25 MB."); return; }
            var bytes = await File.ReadAllBytesAsync(path);
            await Ctx.Documents.AddAsync(Ctx.WriteProfile.Id, info.Name, bytes, null, dlg.Account?.Id, dlg.Note, dlg.ParsedYear);
            Array.Clear(bytes);
            Ctx.Main.ShowToast("Document stored encrypted in this workspace. The original file was not changed or deleted.");
            await RefreshAsync();
        }
        catch (ValidationException ex) { Ctx.Main.ShowToast(string.Join(" ", ex.Errors)); }
        catch (IOException) { Ctx.Main.ShowToast("The file couldn't be read. Close it in other programs and try again."); }
    }

    private static Application.Ledger.ProfileScope ProfileScope(Guid id) => Application.Ledger.ProfileScope.Single(id);

    [RelayCommand]
    private async Task OpenAsync(DocumentRowVm row)
    {
        try
        {
            var bytes = await Ctx.Documents.Store.ReadAsync(row.A.Id);
            // Each open gets its own folder under the session temp root, which is deleted on lock and on exit.
            var dir = Path.Combine(Ctx.Host.SessionTempRoot, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, DocumentService.SafeFileName(row.A.FileName));
            await File.WriteAllBytesAsync(path, bytes);
            Array.Clear(bytes);
            Ctx.Main.Desktop.OpenWithShell(path);
            Ctx.Main.ShowToast("Opened a temporary decrypted copy. It is deleted when you lock BerthPaisa.");
        }
        catch (AttachmentIntegrityException ex) { Ctx.Main.ShowToast(ex.Message); }
    }

    [RelayCommand]
    private async Task SaveCopyAsync(DocumentRowVm row)
    {
        var path = await Ctx.Main.Desktop.PickSaveFileAsync("Save a decrypted copy", DocumentService.SafeFileName(row.A.FileName),
            new FileType(row.A.Extension.TrimStart('.').ToUpperInvariant(), "*" + row.A.Extension));
        if (path is null) return;
        try
        {
            var bytes = await Ctx.Documents.Store.ReadAsync(row.A.Id);
            Infrastructure.IO.AtomicFile.WriteAllBytes(path, bytes);
            Array.Clear(bytes);
            Ctx.Main.ShowToast("Saved an unencrypted copy. Keep it somewhere safe.");
        }
        catch (AttachmentIntegrityException ex) { Ctx.Main.ShowToast(ex.Message); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Ctx.Main.ShowToast("The file couldn't be saved there."); }
    }

    [RelayCommand]
    private async Task EditAsync(DocumentRowVm row)
    {
        var dlg = new DocumentDialog(row.A.FileName, Ctx.ProfileName(row.A.ProfileId), null, row.A);
        if (!await Ctx.Main.ShowDialogAsync(dlg)) return;
        await Ctx.Documents.Store.UpdateAsync(row.A.Id, dlg.Note, dlg.ParsedYear);
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task DeleteAsync(DocumentRowVm row)
    {
        if (!await Ctx.Main.ShowDialogAsync(new ConfirmDialog($"Delete {row.Name}?",
                "The encrypted copy stored in this workspace is permanently removed. Backups made earlier still contain it.", "Delete", destructive: true)))
            return;
        await Ctx.Documents.Store.DeleteAsync(row.A.Id);
        await RefreshAsync();
    }
}

public sealed partial class DocumentDialog : DialogViewModel
{
    private readonly Attachment? _existing;

    public DocumentDialog(string fileName, string profileName, IReadOnlyList<AccountOption>? accounts, Attachment? existing)
    {
        _existing = existing;
        FileName = fileName;
        ProfileName = profileName;
        Accounts = accounts ?? [];
        Account = Accounts.FirstOrDefault();
        Note = existing?.Note ?? "";
        TaxYear = existing?.TaxYear?.ToString(CultureInfo.InvariantCulture) ?? "";
    }

    public override string Title => _existing is null ? "Store document" : "Edit document details";
    public string FileName { get; }
    public string ProfileName { get; }
    public IReadOnlyList<AccountOption> Accounts { get; }
    public bool CanLink => _existing is null && Accounts.Count > 1;
    public string Explanation => "The file is encrypted with this workspace's key and kept inside its folder. BerthPaisa never runs or previews it; opening it uses a temporary decrypted copy that is deleted when you lock.";
    [ObservableProperty] public partial AccountOption? Account { get; set; }
    [ObservableProperty] public partial string Note { get; set; }
    [ObservableProperty] public partial string TaxYear { get; set; }
    public int? ParsedYear { get; private set; }

    [RelayCommand]
    private void Save()
    {
        Error = null;
        if (string.IsNullOrWhiteSpace(TaxYear)) ParsedYear = null;
        else if (int.TryParse(TaxYear, NumberStyles.Integer, CultureInfo.InvariantCulture, out var y) && y is >= 1900 and <= 2200) ParsedYear = y;
        else { Error = "Enter a four-digit tax year, or leave it blank."; return; }
        if (Note.Length > 500) { Error = "Keep the note under 500 characters."; return; }
        Close(true);
    }

    [RelayCommand] private void Cancel() => Close(false);
}
