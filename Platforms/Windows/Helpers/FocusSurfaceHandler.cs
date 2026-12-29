using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Microsoft.Maui.Handlers;
using Microsoft.Maui.Platform;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using StudyFlow.Helpers;
using Point = Windows.Foundation.Point;
using WinBrush = Microsoft.UI.Xaml.Media.SolidColorBrush;

namespace StudyFlow.Platforms.Windows.Helpers;

/// <summary>Parte nativa de <see cref="FocusSurface"/>: actividad, puntero oculto y foco.</summary>
public sealed class FocusSurfaceHandler() : ContentViewHandler(SurfaceMapper, SurfaceCommands)
{
    private static readonly IPropertyMapper<IContentView, IContentViewHandler> SurfaceMapper =
        new PropertyMapper<IContentView, IContentViewHandler>(Mapper)
        {
            [nameof(FocusSurface.IsPointerHidden)] = MapIsPointerHidden,
            [nameof(FocusSurface.AccessibleName)] = static (handler, view) =>
                ((SurfacePanel)handler.PlatformView).AccessibleName = ((FocusSurface)view).AccessibleName,
        };

    private static readonly CommandMapper<IContentView, IContentViewHandler> SurfaceCommands = new(CommandMapper)
    {
        [nameof(FocusSurface.TakeFocus)] = static (handler, _, _) => ((SurfacePanel)handler.PlatformView).TakeFocus(),
    };

    // Si falla, el puntero se queda a la vista: molesta, pero no impide nada.
    private static void MapIsPointerHidden(IContentViewHandler handler, IContentView view)
    {
        try
        {
            ((SurfacePanel)handler.PlatformView).SetPointerHidden(((FocusSurface)view).IsPointerHidden);
        }
        catch (Exception ex)
        {
            handler.MauiContext?.Services.GetService<ILogger<FocusSurfaceHandler>>()?.LogWarning(ex, "No se pudo cambiar el puntero.");
        }
    }

    protected override ContentPanel CreatePlatformView() => new SurfacePanel { CrossPlatformLayout = VirtualView };

    protected override void ConnectHandler(ContentPanel platformView)
    {
        base.ConnectHandler(platformView);
        ((SurfacePanel)platformView).Connect((FocusSurface)VirtualView);
    }

    protected override void DisconnectHandler(ContentPanel platformView)
    {
        ((SurfacePanel)platformView).Disconnect();
        base.DisconnectHandler(platformView);
    }

    private sealed partial class SurfacePanel : ContentPanel
    {
        // Lo que tiene que moverse el ratón: WinUI repite PointerMoved sin movimiento real al cambiar el contenido.
        private const double MinMove = 4;
        private readonly PointerEventHandler _pointerMoved;
        private readonly PointerEventHandler _pointerPressed;
        private FocusSurface? _view;
        private Point? _lastPointer;
        private InputCursor? _blankCursor;

        public SurfacePanel()
        {
            _pointerMoved = OnPointerMoved;
            _pointerPressed = (_, _) => _view?.NotifyActivity(isKeyboard: false);
            IsTabStop = true;
            UseSystemFocusVisuals = false;
            // El anillo de foco de los botones, con el color que se ve sobre lo oscuro.
            RequestedTheme = ElementTheme.Dark;
            // Sin fondo, los huecos entre controles no recibirían el ratón.
            Background = new WinBrush(Microsoft.UI.Colors.Black);
        }

        public string AccessibleName { get; set; } = string.Empty;

        public void Connect(FocusSurface view)
        {
            _view = view;
            // También los que ya haya atendido un botón.
            AddHandler(PointerMovedEvent, _pointerMoved, true);
            AddHandler(PointerPressedEvent, _pointerPressed, true);
            GotFocus += OnGotFocus;
        }

        public void Disconnect()
        {
            _view = null;
            RemoveHandler(PointerMovedEvent, _pointerMoved);
            RemoveHandler(PointerPressedEvent, _pointerPressed);
            GotFocus -= OnGotFocus;
            ProtectedCursor = null;
            _blankCursor?.Dispose();
            _blankCursor = null;
        }

        public void TakeFocus()
        {
            // Con un diálogo abierto el foco es suyo; los tooltips no cuentan.
            if (XamlRoot is null || VisualTreeHelper.GetOpenPopupsForXamlRoot(XamlRoot).Any(popup => popup.Child is not Microsoft.UI.Xaml.Controls.ToolTip)) return;
            Focus(FocusState.Programmatic);
        }

        /// <summary>El puntero vuelve solo si el panel desaparece: cada elemento pone el suyo.</summary>
        public void SetPointerHidden(bool hidden) => ProtectedCursor = hidden ? _blankCursor ??= BlankCursor.Create() : null;

        // Un único elemento con nombre y con sus controles debajo (ContentPanel los ocultaría al tener descripción).
        protected override AutomationPeer OnCreateAutomationPeer() => new SurfacePeer(this);

        private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
        {
            var position = e.GetCurrentPoint(this).Position;
            if (_lastPointer is { } last && Math.Abs(position.X - last.X) < MinMove && Math.Abs(position.Y - last.Y) < MinMove) return;
            var isFirst = _lastPointer is null;
            _lastPointer = position;
            if (!isFirst) _view?.NotifyActivity(isKeyboard: false);
        }

        private void OnGotFocus(object sender, RoutedEventArgs e)
        {
            if (!ReferenceEquals(e.OriginalSource, this)) _view?.NotifyActivity(isKeyboard: true);
        }

        private sealed partial class SurfacePeer(SurfacePanel owner) : FrameworkElementAutomationPeer(owner)
        {
            protected override string GetNameCore() => owner.AccessibleName;
            protected override string GetClassNameCore() => nameof(FocusSurface);
            protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Pane;
            protected override bool IsControlElementCore() => true;
            protected override bool IsContentElementCore() => true;
        }
    }

    /// <summary>
    /// Puntero transparente para un elemento de WinUI. No se usa <c>ShowCursor</c>: cuenta para todo el hilo y podría dejar la
    /// app sin puntero, también en los diálogos.
    /// </summary>
    private static class BlankCursor
    {
        private const int Size = 32;

        public static InputCursor? Create()
        {
            // Máscara a 1 e imagen a 0: no se pinta ningún píxel.
            var mask = new byte[Size * Size / 8];
            Array.Fill(mask, byte.MaxValue);
            var handle = CreateCursor(0, 0, 0, Size, Size, mask, new byte[mask.Length]);
            if (handle == 0) return null;
            using var factory = WinRT.ActivationFactory.Get("Microsoft.UI.Input.InputCursor", typeof(IInputCursorStaticsInterop).GUID);
            var interop = (IInputCursorStaticsInterop)Marshal.GetObjectForIUnknown(factory.ThisPtr);
            Marshal.ThrowExceptionForHR(interop.CreateFromHCursor(handle, out var result));
            try
            {
                return InputCursor.FromAbi(result);
            }
            finally
            {
                Marshal.Release(result);
            }
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern nint CreateCursor(nint instance, int hotSpotX, int hotSpotY, int width, int height, byte[] andMask, byte[] xorMask);
    }

    // microsoft.ui.input.inputcursor.interop.h. Hereda de IInspectable: sus tres métodos ocupan los primeros puestos.
    [ComImport, Guid("ac6f5065-90c4-46ce-beb7-05e138e54117"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IInputCursorStaticsInterop
    {
        void GetIids();
        void GetRuntimeClassName();
        void GetTrustLevel();
        [PreserveSig] int CreateFromHCursor(nint cursor, out nint result);
    }
}
