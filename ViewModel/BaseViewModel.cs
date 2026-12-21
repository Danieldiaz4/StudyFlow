using StudyFlow.Helpers;

namespace StudyFlow.ViewModel;

/// <summary>Estados comunes de pantalla: ocupado, vacío y error.</summary>
public abstract class BaseViewModel : ObservableObject
{
    private bool _isBusy;
    private string? _errorMessage;

    public bool IsBusy
    {
        get => _isBusy;
        protected set { if (SetProperty(ref _isBusy, value)) OnPropertyChanged(nameof(ShowEmptyState)); }
    }

    public string? ErrorMessage
    {
        get => _errorMessage;
        protected set { if (SetProperty(ref _errorMessage, value)) OnPropertyChanged(nameof(HasError)); }
    }

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    /// <summary>La pantalla no tiene datos que mostrar.</summary>
    public virtual bool IsEmpty => false;

    /// <summary>Muestra el estado vacío solo cuando ya terminó la carga (evita el parpadeo inicial).</summary>
    public bool ShowEmptyState => IsEmpty && !IsBusy;

    protected void NotifyEmptyChanged()
    {
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(ShowEmptyState));
    }
}
