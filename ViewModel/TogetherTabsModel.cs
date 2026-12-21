using System.Globalization;
using System.Windows.Input;
using StudyFlow.Helpers;
using StudyFlow.Resources.Strings;
using StudyFlow.Services;

namespace StudyFlow.ViewModel;

/// <summary>
/// Pestañas superiores de Juntos en escritorio (docs/design-system.md §5): Actividad, Salas, Retos y Amigos, con la actual
/// marcada. En WinUI las subpestañas nativas de un <c>Tab</c> de Shell son un desplegable de la barra superior, que en
/// escritorio está oculta: sin esta barra, Salas, Retos y Amigos serían inalcanzables. En móvil siguen las nativas.
/// Cada ViewModel de Juntos crea la suya con su ruta; no guarda estado más allá de cuál es la actual.
/// </summary>
public sealed class TogetherTabsModel
{
    private readonly INavigationService _navigation;

    /// <param name="currentRoute">Ruta relativa de la página que la muestra (<c>ActivityViewModel.Route</c>…).</param>
    /// <param name="onError">Qué hacer si la navegación falla (el ViewModel lo registra y lo muestra).</param>
    public TogetherTabsModel(INavigationService navigation, string currentRoute, Func<Exception, Task> onError)
    {
        _navigation = navigation;
        CurrentRoute = currentRoute;
        SelectCommand = new AsyncRelayCommand<TogetherTabItem>(SelectAsync, onError);
        Tabs =
        [
            new(ActivityViewModel.Route, AppRoutes.Activity, AppResources.Activity_Title, currentRoute, SelectCommand),
            new(RoomsViewModel.Route, AppRoutes.Rooms, AppResources.Rooms_Title, currentRoute, SelectCommand),
            new(ChallengesViewModel.Route, AppRoutes.Challenges, AppResources.Challenges_Title, currentRoute, SelectCommand),
            new(FriendsViewModel.Route, AppRoutes.Friends, AppResources.Friends_Title, currentRoute, SelectCommand),
        ];
    }

    public string CurrentRoute { get; }
    public TogetherTabItem[] Tabs { get; }
    public AsyncRelayCommand<TogetherTabItem> SelectCommand { get; }

    // La actual no vuelve a navegar: Shell la recargaría sin motivo.
    private Task SelectAsync(TogetherTabItem? tab) => tab is null || tab.IsCurrent
        ? Task.CompletedTask
        : _navigation.GoToAsync(tab.AbsoluteRoute);
}

/// <summary>Una opción de <see cref="TogetherTabsModel"/>. Inmutable: cada página tiene su barra.</summary>
public sealed class TogetherTabItem(string route, string absoluteRoute, string title, string currentRoute, ICommand command)
{
    public string Route { get; } = route;
    /// <summary>Ruta absoluta de Shell (<c>//juntos/salas</c>).</summary>
    public string AbsoluteRoute { get; } = absoluteRoute;
    public string Title { get; } = title;
    public bool IsCurrent { get; } = string.Equals(route, currentRoute, StringComparison.Ordinal);
    /// <summary>«Salas de estudio» o «Actividad, pestaña seleccionada» para los lectores de pantalla.</summary>
    public string Description => IsCurrent
        ? string.Format(CultureInfo.CurrentCulture, AppResources.Together_TabSelected, Title)
        : Title;
    public ICommand Command { get; } = command;
}
