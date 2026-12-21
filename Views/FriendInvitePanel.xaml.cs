namespace StudyFlow.Views;

/// <summary>
/// Código de invitación y «Añadir con un código» de Amigos. Solo lógica de vista: <see cref="IsHero"/> elige qué estilos
/// usan los recursos dinámicos <c>Invite*</c> (tarjeta Hero o tarjeta normal), sin duplicar el XAML por variante.
/// </summary>
public partial class FriendInvitePanel : ContentView
{
    public static readonly BindableProperty IsHeroProperty = BindableProperty.Create(
        nameof(IsHero), typeof(bool), typeof(FriendInvitePanel), false,
        propertyChanged: (bindable, _, _) => ((FriendInvitePanel)bindable).ApplyVariant());

    /// <summary>Recurso dinámico, estilo sobre Hero y estilo sobre tarjeta normal.</summary>
    private static readonly (string Key, string Hero, string Card)[] Variants =
    [
        ("InviteCard", "HeroCard", "Card"),
        ("InviteTitle", "HeroTitle", "Title3"),
        ("InviteBody", "HeroFootnote", "BodyMuted"),
        // Sobre el verde del Hero el rojo de error no tiene contraste: el mensaje va en OnHero (el texto ya dice qué pasa).
        ("InviteError", "HeroTitle", "ErrorText"),
        ("InvitePrimary", "AccentButton", "ActionButton"),
        ("InviteSecondary", "HeroSoftButton", "SoftActionButton"),
        ("InviteLink", "HeroLinkButton", "LinkButton"),
        ("InviteCodeBox", "InviteCodeBoxHero", "InviteCodeBoxCard"),
        ("InviteCodeText", "InviteCodeTextHero", "InviteCodeTextCard"),
    ];

    public FriendInvitePanel()
    {
        InitializeComponent();
        ApplyVariant();
    }

    /// <summary>El código como protagonista (tarjeta Hero) o en una tarjeta normal.</summary>
    public bool IsHero { get => (bool)GetValue(IsHeroProperty); set => SetValue(IsHeroProperty, value); }

    private void ApplyVariant()
    {
        foreach (var (key, hero, card) in Variants) Resources[key] = FindStyle(IsHero ? hero : card);
    }

    // Primero los estilos propios de la vista; después los globales de Styles.xaml.
    private object FindStyle(string key)
    {
        if (Resources.TryGetValue(key, out var local)) return local;
        if (Application.Current?.Resources.TryGetValue(key, out var global) == true && global is not null) return global;
        throw new KeyNotFoundException($"No existe el estilo «{key}».");
    }
}
