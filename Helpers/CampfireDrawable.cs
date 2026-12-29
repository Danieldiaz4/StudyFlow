namespace StudyFlow.Helpers;

/// <summary>
/// Escena de la hoguera: suelo iluminado, leña, llamas en tres capas y unas pocas chispas. Todo sale de <see cref="Time"/> con
/// ondas lentas de distinto periodo, así que no se repite a la vista ni parpadea.
/// </summary>
public sealed class CampfireDrawable : IDrawable
{
    // Lado de la escena en unidades: el fuego ocupa unas cuatro de alto.
    private const float SceneUnits = 11;
    private const float MaxUnit = 82;
    private const int SparkCount = 9;

    private static readonly Color Night = Color.FromArgb("#0E0D0B");
    private static readonly Color Glow = Color.FromArgb("#D9691E");
    private static readonly Color StoneDark = Color.FromArgb("#1E1B18");
    private static readonly Color StoneLit = Color.FromArgb("#4A3224");
    private static readonly Color Bark = Color.FromArgb("#2A1A11");
    private static readonly Color BarkLit = Color.FromArgb("#6E3A1B");
    private static readonly Color Wood = Color.FromArgb("#A9683A");
    private static readonly Color WoodRing = Color.FromArgb("#6B3F22");
    private static readonly Color Ember = Color.FromArgb("#FF8A3C");
    private static readonly Color Spark = Color.FromArgb("#FFC27A");
    private static readonly Color OuterFlame = Color.FromArgb("#C2451A");
    private static readonly Color MiddleFlame = Color.FromArgb("#EE8428");
    private static readonly Color InnerFlame = Color.FromArgb("#FFD27A");

    // Lengua: centro y ancho en la base, altura y fase de su balanceo. De atrás adelante.
    private static readonly (float X, float Width, float Height, float Phase)[] Outer =
        [(-1.05f, 1.1f, 1.9f, 0.4f), (1.0f, 1.15f, 2.15f, 2.1f), (-0.45f, 1.5f, 3.3f, 3.7f), (0.4f, 1.6f, 3.9f, 5.2f)];
    private static readonly (float X, float Width, float Height, float Phase)[] Middle =
        [(-0.75f, 0.8f, 1.35f, 1.3f), (0.75f, 0.85f, 1.6f, 4.4f), (-0.2f, 1.15f, 2.35f, 0.2f), (0.3f, 1.1f, 2.75f, 2.8f)];
    private static readonly (float X, float Width, float Height, float Phase)[] Inner =
        [(-0.4f, 0.6f, 0.95f, 3.1f), (0.45f, 0.6f, 1.1f, 0.9f), (0.05f, 0.85f, 1.65f, 5.0f)];
    private static readonly (float X, float Y, float Width, float Height)[] Stones =
        [(-2.75f, 0.12f, 1.0f, 0.62f), (-2.0f, 0.5f, 1.05f, 0.66f), (-1.0f, 0.74f, 1.15f, 0.7f), (0.12f, 0.82f, 1.05f, 0.66f),
         (1.15f, 0.72f, 1.15f, 0.72f), (2.1f, 0.46f, 1.0f, 0.62f), (2.8f, 0.1f, 0.9f, 0.56f)];

    /// <summary>Segundos de la escena.</summary>
    public double Time { get; set; }

    /// <summary>De 0 (brasas) a 1 (fuego vivo).</summary>
    public float Level { get; set; } = 1;

    public void Draw(ICanvas canvas, RectF rect)
    {
        canvas.FillColor = Night;
        canvas.FillRectangle(rect);
        if (rect.Width <= 0 || rect.Height <= 0) return;

        canvas.SaveState();
        var unit = Math.Min(MaxUnit, Math.Min(rect.Width, rect.Height) / SceneUnits);
        canvas.Translate(rect.Center.X, rect.Top + rect.Height * 0.52f);
        canvas.Scale(unit, unit);
        var breath = 1 + 0.035f * Wave(0.7, 1.1f);
        DrawLight(canvas, breath);
        DrawBackLogs(canvas);
        // La capa de fuera se transparenta un poco: deja ver la de dentro y no queda como un recorte.
        DrawFlames(canvas, Outer, OuterFlame.WithAlpha(0.82f));
        DrawFlames(canvas, Middle, MiddleFlame.WithAlpha(0.9f));
        DrawFlames(canvas, Inner, InnerFlame.WithAlpha(0.92f));
        DrawFrontLogs(canvas);
        DrawStones(canvas);
        DrawSparks(canvas);
        canvas.RestoreState();
    }

    private void DrawLight(ICanvas canvas, float breath)
    {
        var strength = 0.35f + 0.65f * Level;
        // Resplandor en el aire y, aplastado, en el suelo.
        FillGlow(canvas, 0, -1.2f, 5.2f * breath, 0.30f * strength);
        canvas.SaveState();
        canvas.Translate(0, 0.45f);
        canvas.Scale(1, 0.26f);
        FillGlow(canvas, 0, 0, 5.6f * breath, 0.42f * strength);
        canvas.RestoreState();
    }

    private static void FillGlow(ICanvas canvas, float x, float y, float radius, float alpha)
    {
        var bounds = new RectF(x - radius, y - radius, radius * 2, radius * 2);
        canvas.SetFillPaint(new RadialGradientPaint(
        [
            new PaintGradientStop(0, Glow.WithAlpha(alpha)),
            new PaintGradientStop(0.35f, Glow.WithAlpha(alpha * 0.5f)),
            new PaintGradientStop(0.7f, Glow.WithAlpha(alpha * 0.13f)),
            new PaintGradientStop(1, Glow.WithAlpha(0)),
        ], new Point(0.5, 0.5), 0.5), bounds);
        canvas.FillEllipse(bounds);
    }

    private void DrawFlames(ICanvas canvas, (float X, float Width, float Height, float Phase)[] tongues, Color color)
    {
        canvas.FillColor = color;
        foreach (var (x, width, height, phase) in tongues)
        {
            var sway = Wave(1.15, phase) * 0.3f;
            var tall = height * (0.22f + 0.78f * Level) * (1 + 0.1f * Wave(1.6, phase * 1.9f));
            var half = width / 2 * (0.7f + 0.3f * Level);
            // La punta va por detrás del cuerpo: la lengua se dobla en vez de inclinarse entera.
            var bend = Wave(1.15, phase - 0.9f) * 0.22f;
            using var path = new PathF();
            path.MoveTo(x - half * 0.55f, 0.18f);
            path.CurveTo(x - half * 1.5f, -tall * 0.24f, x + bend - half * 0.75f, -tall * 0.52f, x + sway, -tall);
            path.CurveTo(x + bend + half * 0.55f, -tall * 0.62f, x + half * 1.6f, -tall * 0.3f, x + half * 0.55f, 0.18f);
            path.QuadTo(x, 0.42f, x - half * 0.55f, 0.18f);
            path.Close();
            canvas.FillPath(path);
        }
    }

    private void DrawBackLogs(ICanvas canvas)
    {
        DrawLog(canvas, -1.75f, 0.12f, 0.95f, -0.5f, 0.5f, endAtStart: true);
        DrawLog(canvas, 1.75f, 0.1f, -0.9f, -0.52f, 0.5f, endAtStart: true);
    }

    private void DrawFrontLogs(ICanvas canvas)
    {
        DrawLog(canvas, -1.95f, 0.42f, 1.35f, 0.06f, 0.56f, endAtStart: true);
        DrawLog(canvas, 2.0f, 0.46f, -0.75f, 0.2f, 0.54f, endAtStart: true);
        // Brasas entre la leña: laten despacio y cada una a su ritmo.
        ReadOnlySpan<(float X, float Y, float Size)> embers = [(-0.62f, 0.4f, 0.17f), (-0.2f, 0.5f, 0.13f), (0.2f, 0.52f, 0.18f), (0.6f, 0.52f, 0.12f), (-1.0f, 0.5f, 0.1f)];
        for (var i = 0; i < embers.Length; i++)
        {
            var (x, y, size) = embers[i];
            var heat = 0.6f + 0.3f * Wave(0.8, i * 1.7f);
            canvas.FillColor = Ember.WithAlpha(heat * 0.3f);
            canvas.FillEllipse(x - size, y - size * 0.7f, size * 2, size * 1.4f);
            canvas.FillColor = Ember.WithAlpha(heat);
            canvas.FillEllipse(x - size * 0.55f, y - size * 0.4f, size * 1.1f, size * 0.8f);
        }
    }

    // Tronco: cuerpo, borde de arriba iluminado por el fuego y corte con su anillo en el extremo que mira hacia fuera.
    private void DrawLog(ICanvas canvas, float x1, float y1, float x2, float y2, float thickness, bool endAtStart)
    {
        canvas.StrokeLineCap = LineCap.Round;
        canvas.StrokeColor = Bark;
        canvas.StrokeSize = thickness;
        canvas.DrawLine(x1, y1, x2, y2);
        canvas.StrokeColor = BarkLit.WithAlpha(0.35f + 0.5f * Level);
        canvas.StrokeSize = thickness * 0.16f;
        var lift = thickness * 0.3f;
        canvas.DrawLine(x1 + (x2 - x1) * 0.16f, y1 + (y2 - y1) * 0.16f - lift, x2, y2 - lift);
        if (!endAtStart) return;
        var width = thickness * 0.62f;
        canvas.FillColor = Wood;
        canvas.FillEllipse(x1 - width / 2, y1 - thickness / 2, width, thickness);
        canvas.StrokeColor = WoodRing;
        canvas.StrokeSize = thickness * 0.06f;
        canvas.DrawEllipse(x1 - width * 0.3f, y1 - thickness * 0.3f, width * 0.6f, thickness * 0.6f);
        canvas.DrawEllipse(x1 - width * 0.12f, y1 - thickness * 0.12f, width * 0.24f, thickness * 0.24f);
    }

    private void DrawStones(ICanvas canvas)
    {
        foreach (var (x, y, width, height) in Stones)
        {
            canvas.FillColor = StoneLit.WithAlpha(0.45f + 0.55f * Level);
            canvas.FillEllipse(x - width / 2, y - height / 2, width, height);
            // La cara de delante queda en sombra: la luz viene del centro.
            canvas.FillColor = StoneDark;
            canvas.FillEllipse(x - width / 2 + Math.Sign(x) * width * 0.05f, y - height / 2 + height * 0.13f, width * 0.98f, height * 0.93f);
        }
    }

    private void DrawSparks(ICanvas canvas)
    {
        var visible = SparkCount * Level;
        for (var i = 0; i < visible; i++)
        {
            // Cada chispa sube en unos segundos, espera su turno y sale por otro lado.
            var period = 5.2 + i * 0.83;
            var turn = Time / period + i * 0.37;
            var age = (float)(turn - Math.Floor(turn));
            if (age > 0.62f) continue;
            var life = age / 0.62f;
            var side = (float)Math.Sin(Math.Floor(turn) * 2.4 + i * 1.9);
            var x = side * (0.5f + life * 1.1f) + 0.18f * Wave(1.7, i * 2.2f) * life;
            var y = -1.6f - life * 3.8f;
            var size = 0.075f * (1 - 0.5f * life);
            canvas.FillColor = Spark.WithAlpha(0.85f * Math.Min(1, life * 6) * (1 - life));
            canvas.FillEllipse(x - size / 2, y - size / 2, size, size);
        }
    }

    // Entre −1 y 1. Tres ondas de periodos que no encajan: el movimiento es suave y tarda mucho en repetirse.
    private float Wave(double speed, float phase) =>
        (float)(Math.Sin(Time * speed + phase) * 0.55 + Math.Sin(Time * speed * 1.73 + phase * 2.1) * 0.3 + Math.Sin(Time * speed * 0.41 + phase * 3.3) * 0.15);
}
