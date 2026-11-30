// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using CommunityToolkit.Mvvm.ComponentModel;

namespace BerthPaisa.App.ViewModels;

public abstract class ViewModelBase : ObservableObject;

/// <summary>A view model that owns resources or subscriptions and must be released on lock/navigation.</summary>
public interface IReleasable
{
    void Release();
}

/// <summary>A dialog shown in the in-window overlay. Completing it hides the overlay.</summary>
public abstract partial class DialogViewModel : ViewModelBase
{
    private readonly TaskCompletionSource<bool> _tcs = new();

    public abstract string Title { get; }
    public virtual double DialogWidth => 460;

    [ObservableProperty] public partial string? Error { get; set; }
    [ObservableProperty] public partial bool IsBusy { get; set; }

    public Task<bool> Completion => _tcs.Task;

    public void Close(bool result) => _tcs.TrySetResult(result);
}
