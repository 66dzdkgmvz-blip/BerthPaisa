// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using BerthPaisa.App.Services;
using BerthPaisa.Application.Ledger;
using BerthPaisa.Domain.Ledger;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BerthPaisa.App.ViewModels.Settings;

public sealed record ProfileRowVm(Profile Profile)
{
    public string Name => Profile.Name;
    public string Kind => Profile.IsPrimary ? "Your profile (default for budgets and affordability)" : Profile.Kind.ToString();
    public bool CanArchive => !Profile.IsPrimary;
}

public sealed record CategoryRowVm(Category Category, bool IsChild)
{
    public string Name => Category.Name;
    public bool IsEssential => Category.IsEssential;
    public string KindLabel => Category.Kind == CategoryKind.Income ? "Income" : Category.IsEssential ? "Essential" : "Spending";
}

/// <summary>Profiles, categories and accounting conventions (workspace data settings).</summary>
public sealed partial class DataSettingsViewModel(WorkspaceContext ctx) : ViewModelBase
{
    [ObservableProperty] public partial IReadOnlyList<ProfileRowVm> Profiles { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<CategoryRowVm> Categories { get; set; } = [];
    [ObservableProperty] public partial string NewProfileName { get; set; } = "";
    [ObservableProperty] public partial ProfileKind NewProfileKind { get; set; } = ProfileKind.Partner;
    [ObservableProperty] public partial string NewCategoryName { get; set; } = "";
    [ObservableProperty] public partial CategoryKind NewCategoryKind { get; set; } = CategoryKind.Expense;
    [ObservableProperty] public partial bool NewCategoryEssential { get; set; }
    [ObservableProperty] public partial string? Error { get; set; }
    [ObservableProperty] public partial bool ExcludeOthersShare { get; set; }
    [ObservableProperty] public partial bool ReimbursementsAsIncome { get; set; }

    public ProfileKind[] ProfileKinds { get; } = [ProfileKind.Partner, ProfileKind.Dependent, ProfileKind.Household, ProfileKind.Other];
    public CategoryKind[] CategoryKinds { get; } = [CategoryKind.Expense, CategoryKind.Income];
    public string CategoriesFor => $"Categories for {ctx.WriteProfile.Name}";

    private bool _loading;

    public async Task LoadAsync()
    {
        _loading = true;
        try
        {
            await ctx.ReloadProfilesAsync();
            Profiles = ctx.Profiles.Select(p => new ProfileRowVm(p)).ToList();
            var cats = await ctx.Store.CategoriesAsync(ProfileScope.Single(ctx.WriteProfile.Id));
            Categories = cats.Where(c => c.ParentId is null).OrderBy(c => c.Kind).ThenBy(c => c.Name)
                .SelectMany(p => new[] { new CategoryRowVm(p, false) }.Concat(cats.Where(c => c.ParentId == p.Id).OrderBy(c => c.Name).Select(c => new CategoryRowVm(c, true))))
                .ToList();
            ExcludeOthersShare = ctx.Current.PersonalSpendingExcludesOthersShare;
            ReimbursementsAsIncome = ctx.Current.ReimbursementsAsIncome;
            OnPropertyChanged(nameof(CategoriesFor));
        }
        finally { _loading = false; }
    }

    partial void OnExcludeOthersShareChanged(bool value)
    {
        if (!_loading) _ = SaveAccountingAsync();
    }

    partial void OnReimbursementsAsIncomeChanged(bool value)
    {
        if (!_loading) _ = SaveAccountingAsync();
    }

    private async Task SaveAccountingAsync()
    {
        await ctx.UpdateSettingsAsync(s => s with { PersonalSpendingExcludesOthersShare = ExcludeOthersShare, ReimbursementsAsIncome = ReimbursementsAsIncome });
        ctx.NotifyDataChanged();
    }

    [RelayCommand]
    private async Task AddProfileAsync()
    {
        Error = null;
        try
        {
            await ctx.Ledger.CreateProfileAsync(NewProfileName, NewProfileKind);
            NewProfileName = "";
            await LoadAsync();
            ctx.SetScope(ctx.ActiveProfile);
            ctx.Main.ShowToast("Profile added. Switch profiles from the top bar.");
        }
        catch (ValidationException ex) { Error = string.Join(" ", ex.Errors); }
    }

    [RelayCommand]
    private async Task RenameProfileAsync(ProfileRowVm row)
    {
        var dlg = new TextPromptDialog("Rename profile", "Profile name", row.Name);
        if (!await ctx.Main.ShowDialogAsync(dlg)) return;
        try
        {
            await ctx.Ledger.RenameProfileAsync(row.Profile, dlg.Value);
            await LoadAsync();
            ctx.SetScope(ctx.ActiveProfile);
        }
        catch (ValidationException ex) { Error = string.Join(" ", ex.Errors); }
    }

    [RelayCommand]
    private async Task ArchiveProfileAsync(ProfileRowVm row)
    {
        if (!row.CanArchive) return;
        var ok = await ctx.Main.ShowDialogAsync(new ConfirmDialog($"Archive {row.Name}?",
            "The profile and its records are hidden from switching and the combined overview. Nothing is deleted.", "Archive"));
        if (!ok) return;
        await ctx.Store.UpdateProfileAsync(row.Profile with { IsArchived = true });
        await ctx.Store.AppendAuditAsync(row.Profile.Id, "profile", row.Profile.Id.ToString(), "delete", "Profile archived");
        if (ctx.ActiveProfile?.Id == row.Profile.Id) ctx.SetScope(null);
        await LoadAsync();
        ctx.SetScope(ctx.ActiveProfile?.Id == row.Profile.Id ? ctx.PrimaryProfile : ctx.ActiveProfile);
    }

    [RelayCommand]
    private async Task AddCategoryAsync()
    {
        Error = null;
        try
        {
            await ctx.Ledger.CreateCategoryAsync(ctx.WriteProfile.Id, NewCategoryName, NewCategoryKind, null, NewCategoryEssential && NewCategoryKind == CategoryKind.Expense);
            NewCategoryName = "";
            await LoadAsync();
            ctx.NotifyDataChanged();
        }
        catch (ValidationException ex) { Error = string.Join(" ", ex.Errors); }
        catch (Microsoft.Data.Sqlite.SqliteException) { Error = "A category with that name already exists."; }
    }

    [RelayCommand]
    private async Task ToggleEssentialAsync(CategoryRowVm row)
    {
        await ctx.Store.UpdateCategoryAsync(row.Category with { IsEssential = !row.Category.IsEssential });
        await LoadAsync();
        ctx.NotifyDataChanged();
    }

    [RelayCommand]
    private async Task RenameCategoryAsync(CategoryRowVm row)
    {
        var dlg = new TextPromptDialog("Rename category", "Category name", row.Name);
        if (!await ctx.Main.ShowDialogAsync(dlg)) return;
        var name = dlg.Value.Trim();
        if (name.Length is 0 or > 60) { Error = "Category names must be 1–60 characters."; return; }
        try
        {
            await ctx.Store.UpdateCategoryAsync(row.Category with { Name = name });
            await LoadAsync();
            ctx.NotifyDataChanged();
        }
        catch (Microsoft.Data.Sqlite.SqliteException) { Error = "A category with that name already exists."; }
    }

    [RelayCommand]
    private async Task ArchiveCategoryAsync(CategoryRowVm row)
    {
        var ok = await ctx.Main.ShowDialogAsync(new ConfirmDialog($"Archive {row.Name}?",
            "It disappears from pickers. Existing transactions keep this category, so history and reports are unchanged.", "Archive"));
        if (!ok) return;
        await ctx.Store.UpdateCategoryAsync(row.Category with { IsArchived = true });
        await LoadAsync();
        ctx.NotifyDataChanged();
    }
}

public sealed partial class TextPromptDialog(string title, string label, string initial) : DialogViewModel
{
    public override string Title { get; } = title;
    public string Label { get; } = label;
    [ObservableProperty] public partial string Value { get; set; } = initial;
    [RelayCommand] private void Save() { if (!string.IsNullOrWhiteSpace(Value)) Close(true); }
    [RelayCommand] private void Cancel() => Close(false);
}
