using Microsoft.Maui.Controls.Handlers;
using Microsoft.Maui.Platform;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using StudyFlow.Helpers;
using Page = Microsoft.UI.Xaml.Controls.Page;
using WinBrush = Microsoft.UI.Xaml.Media.SolidColorBrush;
using WinThickness = Microsoft.UI.Xaml.Thickness;
using WinVisibility = Microsoft.UI.Xaml.Visibility;

namespace StudyFlow.Platforms.Windows.Helpers;

/// <summary>
/// Menú lateral de escritorio (docs/design-system.md §5): las filas las dibuja la plantilla de <c>AppShell</c>, no el
/// <c>NavigationViewItem</c> de WinUI. Corrige lo visto en la prueba manual de la fase 7 del front-end:
/// - Cada fila de WinUI reserva unos 42 de ancho (márgenes, columna de icono y la del desplegable). Con el menú estrecho
///   de 72 la plantilla se quedaba sin sitio y no se veían los iconos. Los márgenes negativos devuelven ese hueco: la
///   plantilla ocupa todo el ancho del menú y pone ella sus 12 de margen.
/// - El indicador de selección de WinUI se pintaba junto a la plantilla, que ya marca la fila activa con BrandSoft.
/// - Por debajo de 1008 de ventana WinUI pasaba a modo compacto (oculta el contenido de cada fila). Con los umbrales a 0
///   se queda abierto y el ancho de 232 o 72 lo pone <c>AppShell</c> con <c>FlyoutWidth</c>.
/// - Cada fila exponía a UI Automation el nombre de la clase de su dato: ahora expone el título de la sección.
/// - El título de la barra de Shell (Juntos, Tú, Sesión…) quedaba pegado al borde: sigue el margen lateral del contenido.
/// - El título de la ventana (se ve sin el menú, en el modo enfoque) salía blanco con el tema claro.
/// - Tras la barra de título se veía el gris de WinUI, solo desde donde acaba el menú: ahora sigue el fondo de la página.
/// Los recursos van en el <c>NavigationView</c> raíz: en escritorio no hay pestañas superiores nativas (Juntos usa su
/// propia barra), así que no afectan a otra cosa.
/// </summary>
public static class ShellMenuHandlers
{
    // En escritorio hay una sola ventana y un solo Shell: su NavigationView, la barra (MauiToolbar) actual con sus dos
    // elementos de título y lo último que se dejó alineado (elemento, ancho de la ventana y ancho de la barra).
    private static NavigationView? _menu;
    private static MauiToolbar? _toolbar;
    private static TextBlock? _toolbarTitle;
    private static ContentControl? _toolbarTitleView;
    private static (FrameworkElement? Shown, double WindowWidth, double ToolbarWidth) _aligned;
    private const int MaxTitleSearches = 20;
    private static TextBlock? _windowTitle;
    private static int _titleSearches;

    private static readonly string[] TransparentKeys =
    [
        "NavigationViewSelectionIndicatorForeground",
        "NavigationViewItemBackgroundPointerOver",
        "NavigationViewItemBackgroundPressed",
        "NavigationViewItemBackgroundSelected",
        "NavigationViewItemBackgroundSelectedPointerOver",
        "NavigationViewItemBackgroundSelectedPressed",
    ];

    public static void Configure() =>
        ShellHandler.Mapper.AppendToMapping("TemplatedSideMenu", (handler, _) =>
        {
            var menu = handler.PlatformView;
            menu.CompactModeThresholdWidth = 0;
            menu.ExpandedModeThresholdWidth = 0;
            // Plantilla de WinUI (NavigationViewItemPresenter en el panel izquierdo): margen del botón 4, columna de icono
            // vacía de 8, ContentPresenter 4,-1,8,-1 y 14 a la derecha del ContentGrid.
            menu.Resources["NavigationViewItemButtonMargin"] = new WinThickness(0);
            menu.Resources["NavigationViewItemContentPresenterMargin"] = new WinThickness(-8, -1, -14, -1);
            // La plantilla pinta la fila activa (BrandSoft) y el ratón encima (Surface2): sin el fondo gris de WinUI.
            var transparent = new WinBrush(Microsoft.UI.Colors.Transparent);
            foreach (var key in TransparentKeys)
                menu.Resources[key] = transparent;
            // Una sola vez por NavigationView: el mapeo se repite con cada cambio de propiedad del Shell.
            if (ReferenceEquals(menu, _menu)) return;
            _menu = menu;
            if (menu.IsLoaded) Attach(menu);
            else menu.Loaded += OnMenuLoaded;
        });

    private static void OnMenuLoaded(object sender, RoutedEventArgs e)
    {
        var menu = (NavigationView)sender;
        menu.Loaded -= OnMenuLoaded;
        Attach(menu);
    }

    // Sin -=: el NavigationView raíz del Shell y su lista de filas viven lo mismo que la ventana.
    private static void Attach(NavigationView menu)
    {
        if (FindDescendant<ItemsRepeater>(menu, "MenuItemsHost") is { } host)
        {
            host.ElementPrepared += OnMenuItemPrepared;
            // Las filas del primer pase ya están preparadas al cargar el menú.
            var count = VisualTreeHelper.GetChildrenCount(host);
            for (var i = 0; i < count; i++)
            {
                if (VisualTreeHelper.GetChild(host, i) is NavigationViewItem item) NameWhenBuilt(item);
            }
        }
        menu.LayoutUpdated += (_, _) =>
        {
            AlignToolbarTitle(menu);
            FollowThemeInWindowTitle(menu);
        };
        AlignToolbarTitle(menu);
        FollowThemeInWindowTitle(menu);
        menu.ActualThemeChanged += (sender, _) => PaintBehindTitleBar(sender);
        PaintBehindTitleBar(menu);
    }

    // La barra de título de MAUI es transparente y deja ver la página raíz de la ventana. El color es el Bg de las páginas.
    private static void PaintBehindTitleBar(FrameworkElement menu)
    {
        if (menu.XamlRoot?.Content is not { } root || FindDescendant<Page>(root, "RootPage") is not { } page) return;
        var key = menu.ActualTheme == ElementTheme.Dark ? "BgDark" : "BgLight";
        if (Microsoft.Maui.Controls.Application.Current?.Resources.TryGetValue(key, out var value) == true && value is Color color)
            page.Background = new WinBrush(color.ToWindowsColor());
    }

    // Título de la ventana (AppTitle de MAUI): está enlazado a un pincel que MAUI lee al activar la ventana y que no sigue
    // el tema; con el claro salía blanco sobre gris. Sin el enlace, el TextBlock usa el color de texto de WinUI, que sí
    // cambia con el tema. Se llama en cada pase de layout: con el título ya encontrado solo comprueba que nadie le haya
    // vuelto a poner color (por ejemplo, al reactivar la ventana). Si aún no existe o se ha recreado, lo busca en el árbol
    // un número limitado de veces, para no recorrerlo en cada pase si MAUI deja de usar AppTitle.
    private static void FollowThemeInWindowTitle(NavigationView menu)
    {
        if (_windowTitle is { IsLoaded: true } shown)
        {
            if (shown.ReadLocalValue(TextBlock.ForegroundProperty) != DependencyProperty.UnsetValue)
                shown.ClearValue(TextBlock.ForegroundProperty);
            return;
        }
        if (_titleSearches >= MaxTitleSearches) return;
        _titleSearches++;
        if (menu.XamlRoot?.Content is not { } root || FindDescendant<TextBlock>(root, "AppTitle") is not { } title) return;
        _windowTitle = title;
        _titleSearches = 0;
        title.ClearValue(TextBlock.ForegroundProperty);
    }

    // Nombre accesible de la fila: el NavigationViewItem lo sacaba de ToString() de su contenido (el nombre de una clase
    // interna de MAUI). Se copia el de la plantilla de AppShell, cuyo Border lleva el título en SemanticProperties.
    private static void OnMenuItemPrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
    {
        if (args.Element is NavigationViewItem item) NameWhenBuilt(item);
    }

    // En diferido: MAUI crea la plantilla de la fila después de prepararla. Si aún no está, se reintenta una vez al cargar.
    private static void NameWhenBuilt(NavigationViewItem item) =>
        item.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (!TryCopyTemplateName(item)) item.Loaded += OnMenuItemLoaded;
        });

    private static void OnMenuItemLoaded(object sender, RoutedEventArgs e)
    {
        var item = (NavigationViewItem)sender;
        item.Loaded -= OnMenuItemLoaded;
        TryCopyTemplateName(item);
    }

    private static bool TryCopyTemplateName(NavigationViewItem item)
    {
        if (item.Content is not DependencyObject content || FindNamed(content) is not { Length: > 0 } name) return false;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(item, name);
        return true;
    }

    private static string? FindNamed(DependencyObject root)
    {
        var name = Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(root);
        if (!string.IsNullOrEmpty(name)) return name;
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            if (FindNamed(VisualTreeHelper.GetChild(root, i)) is { } found) return found;
        }
        return null;
    }

    // El título queda en el margen lateral del contenido: el TextBlock de MauiToolbar (Tú, Sesión…) o el Shell.TitleView
    // de la página (Juntos). Dónde lo pone MAUI depende de la barra (margen propio del TextBlock, flecha atrás…), así
    // que se mide su posición y se ajusta el relleno izquierdo de la barra, que empieza en el borde del contenido.
    // Se llama en cada pase de layout (LayoutUpdated es de todo el árbol): solo mide si cambian el elemento mostrado, el
    // ancho de la ventana o el de la barra.
    private static void AlignToolbarTitle(NavigationView menu)
    {
        if (menu.Header is not MauiToolbar { Visibility: WinVisibility.Visible } toolbar || menu.XamlRoot is null) return;
        // La plantilla de la barra no existe hasta que se muestra por primera vez (Hoy, Plan y Progreso la ocultan). Los
        // dos elementos son de la misma plantilla: se busca de nuevo solo con otra barra o si no se encontró ninguno.
        if (!ReferenceEquals(toolbar, _toolbar) || (_toolbarTitle is null && _toolbarTitleView is null))
        {
            _toolbar = toolbar;
            _toolbarTitle = FindDescendant<TextBlock>(toolbar, "title");
            _toolbarTitleView = FindDescendant<ContentControl>(toolbar, "titleView");
            _aligned = default;
        }
        FrameworkElement? shown = _toolbarTitleView is { Visibility: WinVisibility.Visible, ActualWidth: > 0 } view ? view
            : _toolbarTitle is { ActualWidth: > 0 } text ? text
            : null;
        if (shown is null) return;
        var state = (shown, menu.XamlRoot.Size.Width, toolbar.ActualWidth);
        if (state == _aligned) return;
        var x = shown.TransformToVisual(toolbar).TransformPoint(default).X;
        var target = AdaptiveBreakpoints.SideMargin(menu.XamlRoot.Size.Width);
        if (Math.Abs(x - target) < 0.5)
        {
            _aligned = state;
            return;
        }
        var padding = toolbar.Padding;
        toolbar.Padding = new WinThickness(Math.Max(0, padding.Left + target - x), padding.Top, padding.Right, padding.Bottom);
    }

    private static T? FindDescendant<T>(DependencyObject root, string name) where T : FrameworkElement
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match && match.Name == name) return match;
            if (FindDescendant<T>(child, name) is { } found) return found;
        }
        return null;
    }
}
