// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using CommunityToolkit.Mvvm.ComponentModel;

namespace BerthPaisa.App.ViewModels.Shell;

public abstract partial class PageViewModel : ViewModelBase, IReleasable
{
    public abstract string Title { get; }
    public virtual string? Subtitle => null;

    [ObservableProperty] public partial bool IsLoading { get; set; }
    [ObservableProperty] public partial string? LoadError { get; set; }

    /// <summary>Loads or reloads data. Errors are captured into <see cref="LoadError"/> rather than crashing the shell.</summary>
    public async Task RefreshAsync()
    {
        IsLoading = true;
        LoadError = null;
        try { await LoadAsync(); }
        catch (ObjectDisposedException) { /* workspace locked while loading */ }
        catch (Exception ex)
        {
            LoadError = "This page could not be loaded. Details were written to the local diagnostic log.";
            OnLoadFailed(ex);
        }
        finally { IsLoading = false; }
    }

    protected abstract Task LoadAsync();
    protected virtual void OnLoadFailed(Exception ex) { }
    public virtual void Release() { }
}
