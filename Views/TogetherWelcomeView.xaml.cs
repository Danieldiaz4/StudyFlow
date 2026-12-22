using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace StudyFlow.Views;

/// <summary>Vista previa decorativa de una pestaña de Juntos debajo de la bienvenida sin cuenta.</summary>
public enum TogetherPreviewKind
{
    /// <summary>Sin vista previa (páginas de detalle como la sala o el reto).</summary>
    None,
    Activity,
    Rooms,
    Challenges,
    Friends
}

/// <summary>
/// Bienvenida común de Juntos sin cuenta. Expone el comando que abre la cuenta (parámetro bool: entrar o crear) y, si la sesión ha
/// caducado (<see cref="IsSessionExpired"/>), muestra <see cref="Message"/> y solo la acción de volver a entrar.
/// En modo bienvenida y con <see cref="Preview"/> distinto de <see cref="TogetherPreviewKind.None"/> añade debajo una
/// vista previa de la pestaña.
/// </summary>
/// <remarks>
/// Rendimiento: la vista existe (oculta) también con cuenta, así que la vista previa no está en el XAML. Se crea solo la
/// de <see cref="Preview"/> y solo la primera vez que hace falta (bienvenida y vista visible); si después se oculta, se
/// conserva. Es fontanería de vista: no hay lógica de negocio.
/// </remarks>
public partial class TogetherWelcomeView : ContentView
{
    public static readonly BindableProperty AccountCommandProperty = BindableProperty.Create(
        nameof(AccountCommand), typeof(ICommand), typeof(TogetherWelcomeView));
    public static readonly BindableProperty MessageProperty = BindableProperty.Create(
        nameof(Message), typeof(string), typeof(TogetherWelcomeView), string.Empty);
    public static readonly BindableProperty IsSessionExpiredProperty = BindableProperty.Create(
        nameof(IsSessionExpired), typeof(bool), typeof(TogetherWelcomeView), false,
        propertyChanged: (bindable, _, _) =>
        {
            var view = (TogetherWelcomeView)bindable;
            view.OnPropertyChanged(nameof(IsWelcome));
            view.UpdatePreview();
        });
    public static readonly BindableProperty PreviewProperty = BindableProperty.Create(
        nameof(Preview), typeof(TogetherPreviewKind), typeof(TogetherWelcomeView), TogetherPreviewKind.None,
        propertyChanged: (bindable, _, _) => ((TogetherWelcomeView)bindable).UpdatePreview());

    private TogetherPreviewKind _createdPreview = TogetherPreviewKind.None;
    private bool _isPreviewUpdatePending;

    public TogetherWelcomeView() => InitializeComponent();

    public ICommand? AccountCommand
    {
        get => (ICommand?)GetValue(AccountCommandProperty);
        set => SetValue(AccountCommandProperty, value);
    }

    /// <summary>Texto de la página para la sesión caducada («Tu sesión ha caducado…»).</summary>
    public string Message { get => (string)GetValue(MessageProperty); set => SetValue(MessageProperty, value); }

    public bool IsSessionExpired { get => (bool)GetValue(IsSessionExpiredProperty); set => SetValue(IsSessionExpiredProperty, value); }

    /// <summary>Pestaña cuya vista previa se muestra en modo bienvenida (<see cref="TogetherPreviewKind.None"/>: ninguna).</summary>
    public TogetherPreviewKind Preview { get => (TogetherPreviewKind)GetValue(PreviewProperty); set => SetValue(PreviewProperty, value); }

    /// <summary>Sin cuenta: invitación a crearla (lo contrario de <see cref="IsSessionExpired"/>).</summary>
    public bool IsWelcome => !IsSessionExpired;

    protected override void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        base.OnPropertyChanged(propertyName);
        if (propertyName == IsVisibleProperty.PropertyName) UpdatePreview();
    }

    /// <summary>
    /// Aplaza la decisión al siguiente turno de la UI. La página fija <see cref="Preview"/> antes de tener BindingContext
    /// (<c>IsVisible</c> aún vale true) y el ViewModel notifica RequiresSignIn antes que IsSessionExpired: decidir en el
    /// momento crearía la vista previa también con cuenta o con la sesión caducada.
    /// </summary>
    private void UpdatePreview()
    {
        if (_isPreviewUpdatePending) return;
        _isPreviewUpdatePending = true;
        if (!Dispatcher.Dispatch(ApplyPreview)) _isPreviewUpdatePending = false;
    }

    private void ApplyPreview()
    {
        _isPreviewUpdatePending = false;
        var show = Preview != TogetherPreviewKind.None && IsWelcome && IsVisible;
        if (show && _createdPreview != Preview)
        {
            var preview = CreatePreview(Preview);
            HideFromAccessibility(preview);
            PreviewHost.Content = preview;
            _createdPreview = Preview;
        }
        PreviewHost.IsVisible = show;
    }

    private static View CreatePreview(TogetherPreviewKind kind) => kind switch
    {
        TogetherPreviewKind.Activity => new TogetherActivityPreview(),
        TogetherPreviewKind.Rooms => new TogetherRoomsPreview(),
        TogetherPreviewKind.Challenges => new TogetherChallengesPreview(),
        TogetherPreviewKind.Friends => new TogetherFriendsPreview(),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
    };

    /// <summary>
    /// Saca del árbol accesible la vista previa entera: ocultar solo el contenedor no basta (en Android y Windows los
    /// hijos se seguirían leyendo) y así ningún texto de ejemplo depende de que la plantilla lo marque.
    /// </summary>
    private static void HideFromAccessibility(IVisualTreeElement element)
    {
        if (element is BindableObject bindable) AutomationProperties.SetIsInAccessibleTree(bindable, false);
        foreach (var child in element.GetVisualChildren())
            HideFromAccessibility(child);
    }
}
