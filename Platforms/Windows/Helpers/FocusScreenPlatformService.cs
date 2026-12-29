using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Windowing;
using Microsoft.Win32.SafeHandles;
using StudyFlow.Helpers;

namespace StudyFlow.Platforms.Windows.Helpers;

/// <summary>
/// Pantalla completa con <see cref="AppWindow"/> y suspensión con una petición de energía (<c>PowerSetRequest</c>). La petición
/// es del proceso y no del hilo, como ES_CONTINUOUS, y Windows la suelta si la app se cierra.
/// Al quedarse la ventana sin marco, MAUI oculta por su cuenta la barra de título.
/// </summary>
public sealed class FocusScreenPlatformService(ILogger<FocusScreenPlatformService> logger) : IFocusScreenPlatformService
{
    private AppWindow? _window;
    private AppWindowPresenter? _previous;
    private SafeFileHandle? _request;

    public bool IsSupported => true;

    public void EnterFullScreen(Window window)
    {
        if (_window is not null || window.Handler?.PlatformView is not Microsoft.UI.Xaml.Window native) return;
        try
        {
            var appWindow = native.AppWindow;
            var previous = appWindow.Presenter;
            appWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
            _previous = previous;
            _window = appWindow;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "No se pudo pasar a pantalla completa.");
        }
    }

    public void ExitFullScreen()
    {
        if (_window is not { } window) return;
        _window = null;
        try
        {
            // El mismo presentador de antes conserva el tamaño, la posición y si la ventana estaba maximizada.
            if (_previous is { } previous) window.SetPresenter(previous);
            else window.SetPresenter(AppWindowPresenterKind.Default);
        }
        catch (Exception ex)
        {
            // Con la ventana ya cerrada no hay nada que restaurar.
            logger.LogWarning(ex, "No se pudo salir de la pantalla completa.");
        }
        _previous = null;
    }

    public void KeepSystemAwake(bool keepAwake)
    {
        if (keepAwake == _request is not null) return;
        if (!keepAwake)
        {
            // Cerrar la petición la suelta.
            _request?.Dispose();
            _request = null;
            return;
        }
        var context = new ReasonContext { Flags = SimpleString, Reason = "StudyFlow: study session in progress" };
        var request = PowerCreateRequest(ref context);
        // ExecutionRequired cubre los equipos con espera moderna, donde al apagarse la pantalla se frenan las apps.
        if (request.IsInvalid || !PowerSetRequest(request, SystemRequired))
        {
            logger.LogWarning("No se pudo evitar la suspensión del equipo: error {Error}.", Marshal.GetLastPInvokeError());
            request.Dispose();
            return;
        }
        if (!PowerSetRequest(request, ExecutionRequired))
            logger.LogInformation("Sin petición de ejecución: error {Error}.", Marshal.GetLastPInvokeError());
        _request = request;
    }

    private const uint SimpleString = 1;
    private const int SystemRequired = 1;
    private const int ExecutionRequired = 3;

    // REASON_CONTEXT con texto simple; el relleno llega hasta el tamaño de la otra variante de la unión.
    [StructLayout(LayoutKind.Sequential)]
    private struct ReasonContext
    {
        public uint Version;
        public uint Flags;
        [MarshalAs(UnmanagedType.LPWStr)] public string Reason;
        private readonly nint _padding1;
        private readonly nint _padding2;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeFileHandle PowerCreateRequest(ref ReasonContext context);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PowerSetRequest(SafeFileHandle request, int type);
}
