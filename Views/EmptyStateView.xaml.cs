using System.Windows.Input;
using StudyFlow.Helpers;

namespace StudyFlow.Views;

/// <summary>Estado vacío común de Juntos (§12): ilustración de formas, título, frase y una acción principal opcional.</summary>
public partial class EmptyStateView : ContentView
{
    public static readonly BindableProperty GlyphProperty = BindableProperty.Create(
        nameof(Glyph), typeof(string), typeof(EmptyStateView), Icons.Flag);
    public static readonly BindableProperty TitleProperty = BindableProperty.Create(
        nameof(Title), typeof(string), typeof(EmptyStateView), string.Empty);
    public static readonly BindableProperty MessageProperty = BindableProperty.Create(
        nameof(Message), typeof(string), typeof(EmptyStateView), string.Empty);
    public static readonly BindableProperty ActionTextProperty = BindableProperty.Create(
        nameof(ActionText), typeof(string), typeof(EmptyStateView), string.Empty,
        propertyChanged: (bindable, _, _) => ((EmptyStateView)bindable).OnPropertyChanged(nameof(HasAction)));
    public static readonly BindableProperty ActionHintProperty = BindableProperty.Create(
        nameof(ActionHint), typeof(string), typeof(EmptyStateView), string.Empty);
    public static readonly BindableProperty ActionCommandProperty = BindableProperty.Create(
        nameof(ActionCommand), typeof(ICommand), typeof(EmptyStateView));
    public static readonly BindableProperty IsErrorProperty = BindableProperty.Create(
        nameof(IsError), typeof(bool), typeof(EmptyStateView), false,
        propertyChanged: (bindable, _, _) => ((EmptyStateView)bindable).OnPropertyChanged(nameof(IsEmptyIllustration)));

    public EmptyStateView() => InitializeComponent();

    /// <summary>Glifo de <see cref="Icons"/> en el centro de la ilustración.</summary>
    public string Glyph { get => (string)GetValue(GlyphProperty); set => SetValue(GlyphProperty, value); }
    public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string Message { get => (string)GetValue(MessageProperty); set => SetValue(MessageProperty, value); }
    public string ActionText { get => (string)GetValue(ActionTextProperty); set => SetValue(ActionTextProperty, value); }
    public string ActionHint { get => (string)GetValue(ActionHintProperty); set => SetValue(ActionHintProperty, value); }
    public ICommand? ActionCommand { get => (ICommand?)GetValue(ActionCommandProperty); set => SetValue(ActionCommandProperty, value); }

    public bool HasAction => !string.IsNullOrEmpty(ActionText);

    /// <summary>Variante de error (§12): círculo PriorityHighBg con el icono de aviso en lugar de la ilustración.</summary>
    public bool IsError { get => (bool)GetValue(IsErrorProperty); set => SetValue(IsErrorProperty, value); }

    public bool IsEmptyIllustration => !IsError;
}
