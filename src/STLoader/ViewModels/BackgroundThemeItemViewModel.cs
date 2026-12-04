using STLoader.Models;

namespace STLoader.ViewModels;

/// <summary>
/// View-model item representing an animated background tile in Settings -> Appearance.
/// </summary>
public sealed class BackgroundThemeItemViewModel : ObservableObject
{
    private bool _isSelected;

    public BackgroundThemeItemViewModel(BackgroundThemeDefinition model)
    {
        Model = model;
    }

    public BackgroundThemeDefinition Model { get; }
    public string Key => Model.Key;
    public string DisplayName => Model.DisplayName;
    public string Description => Model.Description;
    public bool IsAnimated => Model.IsAnimated;

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}
