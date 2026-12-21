using System.Globalization;
using Microsoft.Maui.Controls.Shapes;

namespace StudyFlow.Helpers;

/// <summary>
/// Avatar circular con 1 o 2 iniciales, sin fotos (docs/design-system.md §10). El color sale de la paleta
/// <c>Avatar1..6</c> con un hash estable de <see cref="Seed"/> (el Id público, nunca el correo). La propia persona
/// (<see cref="IsSelf"/>) lleva un borde de 2 <c>Accent</c>. Es decorativo: la descripción accesible la pone quien lo usa.
/// </summary>
public class AvatarView : Border
{
    public static readonly BindableProperty NameProperty = BindableProperty.Create(
        nameof(Name), typeof(string), typeof(AvatarView), string.Empty, propertyChanged: Refresh);
    public static readonly BindableProperty SeedProperty = BindableProperty.Create(
        nameof(Seed), typeof(string), typeof(AvatarView), string.Empty, propertyChanged: Refresh);
    public static readonly BindableProperty SizeProperty = BindableProperty.Create(
        nameof(Size), typeof(double), typeof(AvatarView), 44d, propertyChanged: Refresh);
    public static readonly BindableProperty IsSelfProperty = BindableProperty.Create(
        nameof(IsSelf), typeof(bool), typeof(AvatarView), false, propertyChanged: Refresh);
    public static readonly BindableProperty IsStackedProperty = BindableProperty.Create(
        nameof(IsStacked), typeof(bool), typeof(AvatarView), false, propertyChanged: Refresh);
    public static readonly BindableProperty RingProperty = BindableProperty.Create(
        nameof(Ring), typeof(AvatarRing), typeof(AvatarView), AvatarRing.None, propertyChanged: Refresh);

    private readonly Label _initials = new()
    {
        FontFamily = "OpenSansSemibold",
        FontAttributes = FontAttributes.Bold,
        HorizontalTextAlignment = TextAlignment.Center,
        VerticalTextAlignment = TextAlignment.Center,
        HorizontalOptions = LayoutOptions.Center,
        VerticalOptions = LayoutOptions.Center,
        MaxLines = 1,
    };

    public AvatarView()
    {
        StrokeShape = new Ellipse();
        Padding = 0;
        AutomationProperties.SetIsInAccessibleTree(_initials, false);
        Content = _initials;
        Apply();
    }

    /// <summary>Nombre visible del que salen las iniciales.</summary>
    public string Name { get => (string)GetValue(NameProperty); set => SetValue(NameProperty, value); }
    /// <summary>Id público estable del que sale el color.</summary>
    public string Seed { get => (string)GetValue(SeedProperty); set => SetValue(SeedProperty, value); }
    /// <summary>Diámetro: 32, 36–40, 44, 48, 64–72 u 88.</summary>
    public double Size { get => (double)GetValue(SizeProperty); set => SetValue(SizeProperty, value); }
    public bool IsSelf { get => (bool)GetValue(IsSelfProperty); set => SetValue(IsSelfProperty, value); }
    /// <summary>Dentro de un montón: borde de 2 del color de la superficie para separarlo del de debajo (§10).</summary>
    public bool IsStacked { get => (bool)GetValue(IsStackedProperty); set => SetValue(IsStackedProperty, value); }
    /// <summary>
    /// Estado en un reto (§10): <see cref="AvatarRing.Met"/> = borde de 3 <c>Accent</c>; <see cref="AvatarRing.Pending"/> =
    /// borde discontinuo <c>StatusArchivedLine</c>. Gana a <see cref="IsSelf"/> y <see cref="IsStacked"/>. Siempre con texto al lado.
    /// </summary>
    public AvatarRing Ring { get => (AvatarRing)GetValue(RingProperty); set => SetValue(RingProperty, value); }

    /// <summary>
    /// Semilla del color para una cuenta: el Id público en formato "N". Todas las pantallas la calculan así, para que una
    /// persona tenga el mismo color en todas partes. Nunca el correo.
    /// </summary>
    public static string SeedFor(Guid accountId) => accountId.ToString("N");

    /// <summary>Igual que <see cref="SeedFor(Guid)"/>; vacío si la cuenta ya no existe.</summary>
    public static string SeedFor(Guid? accountId) => accountId is { } id ? SeedFor(id) : string.Empty;

    private static void Refresh(BindableObject bindable, object oldValue, object newValue) => ((AvatarView)bindable).Apply();

    private void Apply()
    {
        WidthRequest = HeightRequest = Size;
        _initials.FontSize = Math.Round(Size * 0.38);
        _initials.Text = GetInitials(Name);
        var index = GetColorIndex(Seed);
        SetThemeColor(BackgroundColorProperty, this, $"Avatar{index}Bg");
        SetThemeColor(Label.TextColorProperty, _initials, $"Avatar{index}Text");
        StrokeDashArray = null;
        if (Ring != AvatarRing.None)
        {
            var met = Ring == AvatarRing.Met;
            StrokeThickness = met ? 3 : 2;
            if (!met) StrokeDashArray = [2, 2];
            SetThemeColor(StrokeProperty, this, met ? "Accent" : "StatusArchivedLine");
            return;
        }
        StrokeThickness = IsSelf || IsStacked ? 2 : 0;
        if (IsSelf) SetThemeColor(StrokeProperty, this, "Accent");
        else if (IsStacked) SetThemeColor(StrokeProperty, this, "Surface");
        else Stroke = null;
    }

    private static void SetThemeColor(BindableProperty property, BindableObject target, string key)
    {
        var resources = Application.Current?.Resources;
        if (resources is null) return;
        if (resources.TryGetValue(key + "Light", out var light) && light is Color lightColor
            && resources.TryGetValue(key + "Dark", out var dark) && dark is Color darkColor)
            target.SetAppThemeColor(property, lightColor, darkColor);
    }

    /// <summary>
    /// Iniciales en mayúsculas: la primera letra de la primera y de la última palabra, o solo una si hay una palabra.
    /// Respeta los caracteres compuestos (emoji, letras con marcas).
    /// </summary>
    public static string GetInitials(string? name)
    {
        var words = (name ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return string.Empty;
        var first = FirstTextElement(words[0]);
        var initials = words.Length == 1 ? first : first + FirstTextElement(words[^1]);
        return initials.ToUpper(CultureInfo.CurrentCulture);
    }

    /// <summary>Índice de la paleta (1 a 6) con un hash FNV-1a del texto: el mismo en todas las plataformas y ejecuciones.</summary>
    public static int GetColorIndex(string? seed)
    {
        uint hash = 2166136261;
        foreach (var c in seed ?? string.Empty)
        {
            hash ^= c;
            hash *= 16777619;
        }
        return (int)(hash % 6) + 1;
    }

    private static string FirstTextElement(string word) => StringInfo.GetNextTextElement(word, 0);
}

/// <summary>Borde de estado de un avatar en un reto (§10).</summary>
public enum AvatarRing
{
    None,
    /// <summary>Meta cumplida: borde de 3 Accent.</summary>
    Met,
    /// <summary>Pendiente: borde discontinuo StatusArchivedLine.</summary>
    Pending
}
