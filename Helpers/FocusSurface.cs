namespace StudyFlow.Helpers;

/// <summary>
/// Fondo de las vistas Negro y Hoguera del enfoque. Avisa cuando la persona mueve el ratón, toca o llega con el teclado a un
/// control, puede ocultar el puntero y puede recibir el foco, para que ningún botón oculto se quede con él. Solo hace algo en
/// Windows (<c>Platforms/Windows/Helpers/FocusSurfaceHandler</c>), donde se ofrecen esas vistas.
/// </summary>
public sealed class FocusSurface : ContentView
{
    public static readonly BindableProperty IsPointerHiddenProperty = BindableProperty.Create(
        nameof(IsPointerHidden), typeof(bool), typeof(FocusSurface), false);

    public static readonly BindableProperty AccessibleNameProperty = BindableProperty.Create(
        nameof(AccessibleName), typeof(string), typeof(FocusSurface), string.Empty);

    public bool IsPointerHidden { get => (bool)GetValue(IsPointerHiddenProperty); set => SetValue(IsPointerHiddenProperty, value); }

    /// <summary>
    /// Lo que lee el lector de pantalla al recibir el foco. No es <c>SemanticProperties.Description</c> porque en Windows
    /// ocultaría los controles de dentro.
    /// </summary>
    public string AccessibleName { get => (string)GetValue(AccessibleNameProperty); set => SetValue(AccessibleNameProperty, value); }

    /// <summary>Hay actividad; el valor dice si llega del teclado o del lector de pantalla.</summary>
    public event EventHandler<bool>? ActivityDetected;

    /// <summary>Quita el foco de los controles y lo deja en el fondo: Espacio pausa o reanuda y no pulsa un botón.</summary>
    public void TakeFocus() => Handler?.Invoke(nameof(TakeFocus));

    internal void NotifyActivity(bool isKeyboard) => ActivityDetected?.Invoke(this, isKeyboard);
}
