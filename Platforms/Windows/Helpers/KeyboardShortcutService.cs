using Microsoft.Extensions.Logging;
using StudyFlow.Helpers;
using Xaml = Microsoft.UI.Xaml;
using XamlControls = Microsoft.UI.Xaml.Controls;
using XamlInput = Microsoft.UI.Xaml.Input;
using XamlMedia = Microsoft.UI.Xaml.Media;
using XamlPrimitives = Microsoft.UI.Xaml.Controls.Primitives;
using VirtualKey = global::Windows.System.VirtualKey;
using VirtualKeyModifiers = global::Windows.System.VirtualKeyModifiers;
using InvokedHandler = global::Windows.Foundation.TypedEventHandler<Microsoft.UI.Xaml.Input.KeyboardAccelerator,
    Microsoft.UI.Xaml.Input.KeyboardAcceleratorInvokedEventArgs>;

namespace StudyFlow.Platforms.Windows.Helpers;

/// <summary>
/// Atajos de teclado de Windows con <c>KeyboardAccelerator</c> de WinUI en la raíz de cada ventana: Espacio, F, Ctrl+P,
/// Ctrl+R, Ctrl+N y Esc.
/// No actúa con un diálogo, menú o desplegable abierto (Esc es suyo), y Espacio no se toma si el foco está en un control
/// que lo usa (texto, botones, listas…). Mantener pulsada la tecla no repite el atajo. Todo ocurre en el hilo de la UI.
/// </summary>
public sealed class KeyboardShortcutService(ILogger<KeyboardShortcutService> logger) : KeyboardShortcutDispatcher
{
    private readonly List<WindowHook> _hooks = [];
    // Si se atendió la última pulsación de cada tecla: las repeticiones al mantenerla responden igual.
    private readonly Dictionary<VirtualKey, bool> _lastHandled = [];

    /// <summary>Engancha los atajos a la ventana nativa (desde <c>OnWindowCreated</c>, en el hilo de la UI).</summary>
    public void Attach(Xaml.Window window)
    {
        if (_hooks.Exists(hook => hook.Window == window)) return;
        var hook = new WindowHook(this, window);
        _hooks.Add(hook);
        hook.Start();
    }

    private void Detach(WindowHook hook) => _hooks.Remove(hook);

    private void OnInvoked(XamlInput.KeyboardAccelerator sender, XamlInput.KeyboardAcceleratorInvokedEventArgs args,
        KeyboardShortcut shortcut, HashSet<VirtualKey> pressed)
    {
        // Tecla mantenida: el sistema repite el KeyDown. No se vuelve a avisar para no alternar sin parar.
        if (pressed.Contains(sender.Key))
        {
            args.Handled = _lastHandled.TryGetValue(sender.Key, out var handled) && handled;
            return;
        }
        // Si no se puede atender (popup abierto, foco en texto), la tecla no se registra: su KeyUp puede ir al popup
        // y no llegar a la raíz, y la tecla se quedaría marcada como pulsada.
        var xamlRoot = (args.Element as Xaml.UIElement)?.XamlRoot;
        if (xamlRoot is null || !CanHandle(shortcut, xamlRoot)) return;
        pressed.Add(sender.Key);
        var result = TryDispatch(shortcut);
        _lastHandled[sender.Key] = result;
        args.Handled = result;
    }

    private bool TryDispatch(KeyboardShortcut shortcut)
    {
        try
        {
            return Dispatch(shortcut);
        }
        catch (Exception ex)
        {
            // Una excepción aquí cerraría la app desde el bucle de mensajes de WinUI.
            logger.LogError(ex, "Keyboard shortcut {Shortcut} handler failed.", shortcut);
            return false;
        }
    }

    private static bool CanHandle(KeyboardShortcut shortcut, Xaml.XamlRoot xamlRoot)
    {
        if (HasOpenPopup(xamlRoot)) return false;
        var focused = XamlInput.FocusManager.GetFocusedElement(xamlRoot);
        return shortcut switch
        {
            KeyboardShortcut.TogglePause => !UsesSpace(focused),
            // Esc mientras se escribe no navega: se perdería lo escrito sin confirmar.
            KeyboardShortcut.GoBack or KeyboardShortcut.ToggleFocus => !IsTextInput(focused),
            _ => true,
        };
    }

    // Diálogos (DisplayAlert es un ContentDialog), menús y desplegables; los tooltips no cuentan.
    private static bool HasOpenPopup(Xaml.XamlRoot xamlRoot) =>
        XamlMedia.VisualTreeHelper.GetOpenPopupsForXamlRoot(xamlRoot).Any(popup => popup.Child is not XamlControls.ToolTip);

    private static bool IsTextInput(object? focused) => focused is XamlControls.TextBox or XamlControls.PasswordBox
        or XamlControls.RichEditBox or XamlControls.AutoSuggestBox or XamlControls.NumberBox;

    // Controles en los que Espacio escribe, pulsa, marca o selecciona.
    private static bool UsesSpace(object? focused) => IsTextInput(focused) || focused is XamlPrimitives.ButtonBase
        or XamlControls.ToggleSwitch or XamlControls.ComboBox or XamlControls.Slider or XamlPrimitives.SelectorItem
        or XamlControls.RatingControl or XamlControls.CalendarView or XamlControls.CalendarDatePicker
        or XamlControls.DatePicker or XamlControls.TimePicker;

    /// <summary>Aceleradores de una ventana. Se enganchan a su contenido al activarse (en OnWindowCreated aún no existe).</summary>
    private sealed class WindowHook
    {
        private readonly KeyboardShortcutService _owner;
        private readonly HashSet<VirtualKey> _pressed = [];
        private readonly List<(XamlInput.KeyboardAccelerator Accelerator, InvokedHandler Handler)> _accelerators = [];
        private readonly XamlInput.KeyEventHandler _keyUpHandler;
        private Xaml.UIElement? _root;

        public WindowHook(KeyboardShortcutService owner, Xaml.Window window)
        {
            _owner = owner;
            Window = window;
            _keyUpHandler = OnKeyUp;
        }

        public Xaml.Window Window { get; }

        public void Start()
        {
            Window.Activated += OnActivated;
            Window.Closed += OnClosed;
            AttachToContent();
        }

        private void OnActivated(object sender, Xaml.WindowActivatedEventArgs args)
        {
            // Al perder el foco puede perderse el KeyUp: se olvidan las teclas pulsadas.
            if (args.WindowActivationState == Xaml.WindowActivationState.Deactivated) _pressed.Clear();
            else AttachToContent();
        }

        private void OnClosed(object sender, Xaml.WindowEventArgs args)
        {
            Window.Activated -= OnActivated;
            Window.Closed -= OnClosed;
            DetachFromContent();
            _owner.Detach(this);
        }

        private void AttachToContent()
        {
            if (Window.Content is not { } content || ReferenceEquals(content, _root)) return;
            DetachFromContent();
            _root = content;
            // Sin la sugerencia del atajo en los tooltips de los controles.
            content.KeyboardAcceleratorPlacementMode = XamlInput.KeyboardAcceleratorPlacementMode.Hidden;
            Add(content, VirtualKey.Space, VirtualKeyModifiers.None, KeyboardShortcut.TogglePause);
            Add(content, VirtualKey.F, VirtualKeyModifiers.None, KeyboardShortcut.ToggleFocus);
            Add(content, VirtualKey.N, VirtualKeyModifiers.Control, KeyboardShortcut.NewGoal);
            Add(content, VirtualKey.P, VirtualKeyModifiers.Control, KeyboardShortcut.Pause);
            Add(content, VirtualKey.R, VirtualKeyModifiers.Control, KeyboardShortcut.Resume);
            Add(content, VirtualKey.Escape, VirtualKeyModifiers.None, KeyboardShortcut.GoBack);
            // handledEventsToo: el KeyUp llega aunque lo consuma un control.
            content.AddHandler(Xaml.UIElement.KeyUpEvent, _keyUpHandler, true);
        }

        private void Add(Xaml.UIElement content, VirtualKey key, VirtualKeyModifiers modifiers, KeyboardShortcut shortcut)
        {
            var accelerator = new XamlInput.KeyboardAccelerator { Key = key, Modifiers = modifiers };
            InvokedHandler handler = (sender, args) => _owner.OnInvoked(sender, args, shortcut, _pressed);
            accelerator.Invoked += handler;
            content.KeyboardAccelerators.Add(accelerator);
            _accelerators.Add((accelerator, handler));
        }

        private void DetachFromContent()
        {
            if (_root is null) return;
            foreach (var (accelerator, handler) in _accelerators)
            {
                accelerator.Invoked -= handler;
                _root.KeyboardAccelerators.Remove(accelerator);
            }
            _accelerators.Clear();
            _root.RemoveHandler(Xaml.UIElement.KeyUpEvent, _keyUpHandler);
            _root = null;
            _pressed.Clear();
        }

        private void OnKeyUp(object sender, XamlInput.KeyRoutedEventArgs e) => _pressed.Remove(e.Key);
    }
}
