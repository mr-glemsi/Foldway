namespace Foldway.App.ViewModels;

public sealed class OnboardingEngineItemViewModel : ObservableObject
{
    private bool _isSelected;
    private bool _isAlreadyAvailable;
    private string _statusText = string.Empty;

    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Formats { get; init; }
    public required string Description { get; init; }
    public required string SizeText { get; init; }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    public bool IsAlreadyAvailable
    {
        get => _isAlreadyAvailable;
        set
        {
            if (SetProperty(ref _isAlreadyAvailable, value))
                OnPropertyChanged(nameof(CanToggleSelection));
        }
    }

    public bool CanToggleSelection => !IsAlreadyAvailable;

    public string StatusText
    {
        get => _statusText;
        set => SetProperty(ref _statusText, value);
    }
}
