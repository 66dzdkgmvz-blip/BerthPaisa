// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using BerthPaisa.App.ViewModels;

namespace BerthPaisa.App;

/// <summary>Explicit view-model → view registry (no reflection by name; trim-safe and predictable).</summary>
public sealed class ViewLocator : IDataTemplate
{
    private static readonly Dictionary<Type, Func<Control>> Map = new();

    static ViewLocator() => ViewRegistry.RegisterAll();

    public static void Register<TViewModel, TView>() where TView : Control, new() => Map[typeof(TViewModel)] = () => new TView();

    public Control? Build(object? param)
    {
        if (param is null) return null;
        for (var t = param.GetType(); t is not null; t = t.BaseType)
            if (Map.TryGetValue(t, out var factory)) return factory();
        return new TextBlock { Text = $"No view registered for {param.GetType().Name}" };
    }

    public bool Match(object? data) => data is ViewModelBase;
}
