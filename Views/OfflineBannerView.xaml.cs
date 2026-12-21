using System.Windows.Input;

namespace StudyFlow.Views;

/// <summary>
/// Aviso «Sin conexión» común de Juntos (§12). <see cref="Message"/> es el <c>StaleNotice</c> del ViewModel («Mostrando los
/// datos de las 10:05…») y <see cref="RetryCommand"/>, su comando de refresco; sin comando no se muestra Reintentar.
/// </summary>
public partial class OfflineBannerView : ContentView
{
    public static readonly BindableProperty MessageProperty = BindableProperty.Create(
        nameof(Message), typeof(string), typeof(OfflineBannerView), string.Empty);
    public static readonly BindableProperty RetryCommandProperty = BindableProperty.Create(
        nameof(RetryCommand), typeof(ICommand), typeof(OfflineBannerView),
        propertyChanged: (bindable, _, _) => ((OfflineBannerView)bindable).OnPropertyChanged(nameof(HasRetry)));

    public OfflineBannerView() => InitializeComponent();

    public string Message { get => (string)GetValue(MessageProperty); set => SetValue(MessageProperty, value); }

    public ICommand? RetryCommand { get => (ICommand?)GetValue(RetryCommandProperty); set => SetValue(RetryCommandProperty, value); }

    public bool HasRetry => RetryCommand is not null;
}
