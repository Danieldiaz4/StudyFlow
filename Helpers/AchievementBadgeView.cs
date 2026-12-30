using StudyFlow.Models;

namespace StudyFlow.Helpers;

/// <summary>
/// Símbolo de un logro: cuadrado redondeado como el logo, con línea gruesa y una sola pieza ámbar.
/// El fondo dice el nivel: 1, verde claro; 2, verde de marca; 3, verde de marca con un borde ámbar por fuera. Bloqueado, en
/// gris y sin ámbar. Un único <see cref="GraphicsView"/> por logro, nítido a cualquier tamaño: se adapta al menor de sus
/// lados y deja siempre el sitio del borde, para que todos los cuadrados midan lo mismo.
/// Los logros propios van en un círculo (<see cref="IsCircle"/>), siempre de nivel 1.
/// Los colores salen del estilo implícito de <c>Styles.xaml</c>. Es decorativo: la descripción la pone quien lo usa.
/// </summary>
public sealed class AchievementBadgeView : GraphicsView, IDrawable
{
    // El cuadrado mide 100 y el borde de nivel 3 llega a 118,5: el lienzo es de 120.
    private const float Canvas = 120, Inset = 10, StrokeWidth = 6;

    public static readonly BindableProperty SymbolProperty = Create(nameof(Symbol), AchievementSymbol.Unknown);
    public static readonly BindableProperty LevelProperty = Create(nameof(Level), 1);
    public static readonly BindableProperty IsUnlockedProperty = Create(nameof(IsUnlocked), true);
    public static readonly BindableProperty IsCircleProperty = Create(nameof(IsCircle), false);
    public static readonly BindableProperty SoftColorProperty = Create(nameof(SoftColor), Colors.LightGray);
    public static readonly BindableProperty OnSoftColorProperty = Create(nameof(OnSoftColor), Colors.Black);
    public static readonly BindableProperty StrongColorProperty = Create(nameof(StrongColor), Colors.Black);
    public static readonly BindableProperty OnStrongColorProperty = Create(nameof(OnStrongColor), Colors.White);
    public static readonly BindableProperty AccentColorProperty = Create(nameof(AccentColor), Colors.Orange);
    public static readonly BindableProperty OnStrongAccentColorProperty = Create(nameof(OnStrongAccentColor), Colors.Orange);
    public static readonly BindableProperty LockedColorProperty = Create(nameof(LockedColor), Colors.LightGray);
    public static readonly BindableProperty OnLockedColorProperty = Create(nameof(OnLockedColor), Colors.Gray);

    public AchievementBadgeView()
    {
        Drawable = this;
        InputTransparent = true;
        AutomationProperties.SetIsInAccessibleTree(this, false);
    }

    public AchievementSymbol Symbol { get => (AchievementSymbol)GetValue(SymbolProperty); set => SetValue(SymbolProperty, value); }
    /// <summary>De 1 a 3.</summary>
    public int Level { get => (int)GetValue(LevelProperty); set => SetValue(LevelProperty, value); }
    public bool IsUnlocked { get => (bool)GetValue(IsUnlockedProperty); set => SetValue(IsUnlockedProperty, value); }
    /// <summary>Logro propio: círculo en lugar de cuadrado redondeado.</summary>
    public bool IsCircle { get => (bool)GetValue(IsCircleProperty); set => SetValue(IsCircleProperty, value); }
    /// <summary>Fondo y línea del nivel 1.</summary>
    public Color SoftColor { get => (Color)GetValue(SoftColorProperty); set => SetValue(SoftColorProperty, value); }
    public Color OnSoftColor { get => (Color)GetValue(OnSoftColorProperty); set => SetValue(OnSoftColorProperty, value); }
    /// <summary>Fondo y línea de los niveles 2 y 3.</summary>
    public Color StrongColor { get => (Color)GetValue(StrongColorProperty); set => SetValue(StrongColorProperty, value); }
    public Color OnStrongColor { get => (Color)GetValue(OnStrongColorProperty); set => SetValue(OnStrongColorProperty, value); }
    /// <summary>Pieza ámbar del nivel 1 y borde del nivel 3.</summary>
    public Color AccentColor { get => (Color)GetValue(AccentColorProperty); set => SetValue(AccentColorProperty, value); }
    /// <summary>Pieza ámbar de los niveles 2 y 3.</summary>
    public Color OnStrongAccentColor { get => (Color)GetValue(OnStrongAccentColorProperty); set => SetValue(OnStrongAccentColorProperty, value); }
    public Color LockedColor { get => (Color)GetValue(LockedColorProperty); set => SetValue(LockedColorProperty, value); }
    public Color OnLockedColor { get => (Color)GetValue(OnLockedColorProperty); set => SetValue(OnLockedColorProperty, value); }

    private static BindableProperty Create<T>(string name, T defaultValue) => BindableProperty.Create(
        name, typeof(T), typeof(AchievementBadgeView), defaultValue, propertyChanged: static (view, _, _) => ((GraphicsView)view).Invalidate());

    // Sobre el tamaño de la vista y no sobre el rectángulo sucio, como ProgressBarView.
    public void Draw(ICanvas canvas, RectF dirtyRect)
    {
        var scale = (float)Math.Min(Width, Height) / Canvas;
        if (!(scale > 0)) return;
        var isStrong = Level >= 2;
        var (background, line, accent) = !IsUnlocked ? (LockedColor, OnLockedColor, OnLockedColor)
            : isStrong ? (StrongColor, OnStrongColor, OnStrongAccentColor)
            : (SoftColor, OnSoftColor, AccentColor);

        canvas.SaveState();
        canvas.Antialias = true;
        canvas.Translate((float)Width / 2 - (Canvas / 2 - Inset) * scale, (float)Height / 2 - (Canvas / 2 - Inset) * scale);
        canvas.FillColor = background;
        if (IsCircle) canvas.FillEllipse(0, 0, 100 * scale, 100 * scale);
        else canvas.FillRoundedRectangle(0, 0, 100 * scale, 100 * scale, 25 * scale);
        if (IsUnlocked && Level >= 3)
        {
            canvas.StrokeColor = AccentColor;
            canvas.StrokeSize = 4.5f * scale;
            canvas.DrawRoundedRectangle(-7 * scale, -7 * scale, 114 * scale, 114 * scale, 32 * scale);
        }
        canvas.StrokeLineCap = LineCap.Round;
        canvas.StrokeLineJoin = LineJoin.Round;
        foreach (var part in AchievementSymbols.PartsOf(Symbol))
        {
            var path = part.Path.AsScaledPath(scale);
            var color = part.IsAccent ? accent : line;
            if (part.IsFilled)
            {
                canvas.FillColor = color;
                canvas.FillPath(path);
            }
            if (part.StrokeWidth <= 0) continue;
            canvas.StrokeColor = color;
            canvas.StrokeSize = part.StrokeWidth * scale;
            canvas.DrawPath(path);
        }
        canvas.RestoreState();
    }

    /// <summary>Trazos de cada símbolo en un lienzo de 100 × 100. Se leen una sola vez.</summary>
    private static class AchievementSymbols
    {
        internal sealed record Part(PathF Path, bool IsAccent, bool IsFilled, float StrokeWidth);

        private static readonly Dictionary<AchievementSymbol, Part[]> Parts = new()
        {
            // Reloj: las agujas en ámbar.
            [AchievementSymbol.Hours] =
            [
                Line("M50 25C63.8 25 75 36.2 75 50C75 63.8 63.8 75 50 75C36.2 75 25 63.8 25 50C25 36.2 36.2 25 50 25Z"),
                Accent("M50 35L50 50L60 56")
            ],
            // Libro abierto con marcapáginas (debajo de la línea, como en el logo).
            [AchievementSymbol.Sessions] =
            [
                Fill("M57.5 38L64 36.5L64 52L60.7 49L57.5 52Z"),
                Line("M50 41C45 37 38 35 30 35.5L30 64C38 63.5 45 65 50 69C55 65 62 63.5 70 64L70 35.5C62 35 55 37 50 41Z"),
                Line("M50 41L50 69")
            ],
            // Calendario con un día marcado.
            [AchievementSymbol.Days] =
            [
                Line("M36 31L64 31C68.4 31 72 34.6 72 39L72 64C72 68.4 68.4 72 64 72L36 72C31.6 72 28 68.4 28 64L28 39C28 34.6 31.6 31 36 31Z"),
                Line("M28 44L72 44"), Line("M40 25L40 34"), Line("M60 25L60 34"),
                Fill("M58 52.5C61 52.5 63.5 55 63.5 58C63.5 61 61 63.5 58 63.5C55 63.5 52.5 61 52.5 58C52.5 55 55 52.5 58 52.5Z")
            ],
            // Escalera.
            [AchievementSymbol.Streak] = [Line("M28 68L40 68L40 56L52 56L52 44L64 44"), Accent("M64 44L64 32L74 32")],
            // Bandera.
            [AchievementSymbol.Goal] = [Line("M36 74L36 27"), Fill("M36 30L68 30L60 41L68 52L36 52Z", 4)],
            // Cuatro días: cuatro trazos y el último en ámbar.
            [AchievementSymbol.Week] = [Line("M32 34L32 66"), Line("M44 34L44 66"), Line("M56 34L56 66"), Accent("M68 34L68 66")],
            // Flecha de vuelta.
            [AchievementSymbol.Return] = [Line("M33 40L57 40C64.7 40 71 46.3 71 54C71 61.7 64.7 68 57 68L36 68"), Accent("M42 30L32 40L42 50")],
            // Solo para los logros propios: lápiz con su trazo, birrete con borla, matraz con líquido, código, bocadillo, gráfica y nota.
            [AchievementSymbol.Pencil] = [Line("M34 55L59 30L69 40L44 65L31 68Z"), Accent("M53 70L70 70")],
            [AchievementSymbol.Graduation] =
            [
                Line("M48 31L73 43L48 55L23 43Z"), Line("M34 50L34 62C41 69 55 69 62 62L62 50"), Accent("M74 45L74 62")
            ],
            [AchievementSymbol.Flask] =
            [
                Line("M41 28L59 28"), Line("M45 29L45 44L31 67C29.5 70 31 72 34 72L66 72C69 72 70.5 70 69 67L55 44L55 29"), Accent("M43 60L57 60")
            ],
            [AchievementSymbol.Code] = [Line("M38 36L24 50L38 64"), Line("M62 36L76 50L62 64"), Accent("M54 33L46 67")],
            [AchievementSymbol.Speech] =
            [
                Line("M34 31L66 31C70.4 31 74 34.6 74 39L74 54C74 58.4 70.4 62 66 62L52 62L39 73L39 62L34 62C29.6 62 26 58.4 26 54L26 39C26 34.6 29.6 31 34 31Z"),
                Accent("M40 46.5L60 46.5")
            ],
            [AchievementSymbol.Chart] = [Line("M30 28L30 70L73 70"), Accent("M42 57L51 46L59 52L71 35")],
            [AchievementSymbol.Music] =
            [
                Line("M43 65L43 35L69 29L69 59"), Line("M62 53C65.9 53 69 56.1 69 60C69 63.9 65.9 67 62 67C58.1 67 55 63.9 55 60C55 56.1 58.1 53 62 53Z"),
                Fill("M36 58C39.9 58 43 61.1 43 65C43 68.9 39.9 72 36 72C32.1 72 29 68.9 29 65C29 61.1 32.1 58 36 58Z")
            ],
            // Logro que esta versión no conoce: una marca de conseguido.
            [AchievementSymbol.Unknown] = [Line("M33 52L45 64"), Accent("M45 64L68 38")]
        };

        public static IReadOnlyList<Part> PartsOf(AchievementSymbol symbol) => Parts.GetValueOrDefault(symbol) ?? Parts[AchievementSymbol.Unknown];

        private static Part Line(string data) => new(PathBuilder.Build(data), false, false, AchievementBadgeView.StrokeWidth);
        private static Part Accent(string data) => new(PathBuilder.Build(data), true, false, AchievementBadgeView.StrokeWidth);
        private static Part Fill(string data, float strokeWidth = 0) => new(PathBuilder.Build(data), true, true, strokeWidth);
    }
}
