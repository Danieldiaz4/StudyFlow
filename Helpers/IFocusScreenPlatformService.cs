namespace StudyFlow.Helpers;

/// <summary>
/// Pantalla completa y suspensión del equipo para las vistas Negro y Hoguera del enfoque. Solo Windows
/// (<c>Platforms/Windows/Helpers/FocusScreenPlatformService</c>); en el resto solo existe la vista del reloj. Se usa desde el
/// hilo de la UI y nunca lanza.
/// </summary>
public interface IFocusScreenPlatformService
{
    bool IsSupported { get; }

    /// <summary>Pone la ventana a pantalla completa. Sin efecto si ya lo está por esta llamada.</summary>
    void EnterFullScreen(Window window);

    /// <summary>Devuelve la ventana a como estaba. Se puede llamar siempre.</summary>
    void ExitFullScreen();

    /// <summary>
    /// Evita que el equipo se suspenda por inactividad, pero deja que la pantalla se apague. Con <c>false</c> se suelta.
    /// </summary>
    void KeepSystemAwake(bool keepAwake);
}

/// <summary>Android, iOS, Mac Catalyst y <c>net10.0</c> (tests): sin vistas a pantalla completa.</summary>
public sealed class NoFocusScreenPlatformService : IFocusScreenPlatformService
{
    public bool IsSupported => false;
    public void EnterFullScreen(Window window) { }
    public void ExitFullScreen() { }
    public void KeepSystemAwake(bool keepAwake) { }
}
