namespace StudyFlow.Helpers;

/// <summary>
/// Fuego de la hoguera: una simulación pequeña de aire caliente en 2D. La leña calienta el aire, el aire sube, se arremolina y
/// se enfría; el color sale de la temperatura. No hay bucle: no se repite nunca. Lógica pura, sin MAUI y sin reservar memoria
/// en cada fotograma. No es segura entre hilos: la usa uno cada vez.
/// </summary>
public sealed class FireSimulation
{
    public const int Width = 144;
    public const int Height = 176;
    /// <summary>Píxeles de la imagen por celda: el borde de la llama se calcula ya ampliado y queda nítido.</summary>
    public const int Scale = 3;
    public const int ImageWidth = Width * Scale;
    public const int ImageHeight = Height * Scale;
    public const float StepSeconds = 1f / 30;

    private const int PressureSteps = 18;
    private const int SparkCount = 26;
    private const int BackDelay = 23;
    private const float BackHeat = 0.74f;
    private const int Cells = Width * Height;

    // Focos de la leña: centro, anchura y fuerza. Cada uno respira a su ritmo.
    private static readonly (float X, float Spread, float Power)[] Beds =
        [(0.25f, 0.05f, 0.85f), (0.34f, 0.055f, 1.05f), (0.43f, 0.06f, 1.2f), (0.52f, 0.06f, 1.25f), (0.61f, 0.058f, 1.12f), (0.70f, 0.052f, 0.95f), (0.77f, 0.04f, 0.75f)];
    private static readonly uint[] Palette = CreatePalette();

    private readonly Random _random;
    private readonly float[]? _mask;
    private float[] _u = new float[Cells], _v = new float[Cells], _heat = new float[Cells];
    private float[] _u2 = new float[Cells], _v2 = new float[Cells], _heat2 = new float[Cells];
    private float[] _pressure = new float[Cells];
    private readonly float[] _divergence = new float[Cells], _curl = new float[Cells];
    private readonly float[] _row = new float[ImageWidth * Height];
    // Temperaturas de los últimos fotogramas: la llama de detrás es la de hace un momento, vista del revés.
    private readonly float[] _past = new float[Cells * BackDelay];
    private readonly float[] _shown = new float[Cells];
    private int _pastAt;
    private readonly Spark[] _sparks = new Spark[SparkCount];
    private double _time;

    /// <param name="mask">Cuánto se ve el fuego en cada píxel de la imagen (0 a 1): la leña de delante lo tapa.</param>
    public FireSimulation(int seed, float[]? mask = null)
    {
        _random = new Random(seed);
        _mask = mask;
        _time = _random.NextDouble() * 1000;
    }

    /// <summary>De 0 (brasas) a 1 (fuego vivo).</summary>
    public float Level { get; set; } = 1;

    /// <summary>Luz que da el fuego ahora, alrededor de 1 con el fuego vivo. Sin saltos bruscos.</summary>
    public float Light { get; private set; } = 1;

    public void Step()
    {
        _time += StepSeconds;
        AddHeat();
        AddForces();
        Project();
        Advect();
        MoveSparks();
        Blend();
    }

    private void AddHeat()
    {
        for (var i = 0; i < Beds.Length; i++)
        {
            var (x, spread, power) = Beds[i];
            var breath = 0.72f + 0.34f * Wave(2.3, i * 1.9f) + 0.2f * Wave(5.9, i * 4.1f);
            var heat = Math.Clamp(power * breath, 0, 1.25f) * (0.24f + 0.76f * Level);
            var center = (x + 0.018f * Wave(1.3, i * 2.7f)) * Width;
            var radius = spread * Width * (0.55f + 0.45f * Level);
            // Los del centro, algo más arriba: la leña está apilada.
            var top = Height - 15 - (int)(9 * (1 - Math.Abs(x - 0.495f) * 4));
            for (var y = top; y < top + 7; y++)
            {
                for (var cx = Math.Max(1, (int)(center - radius * 2)); cx <= Math.Min(Width - 2, (int)(center + radius * 2)); cx++)
                {
                    var d = (cx - center) / radius;
                    var grain = 0.7f + 0.6f * _random.NextSingle();
                    var target = heat * MathF.Exp(-d * d) * grain;
                    ref var cell = ref _heat[y * Width + cx];
                    if (target > cell) cell += (target - cell) * 0.5f;
                }
            }
        }
    }

    private void AddForces()
    {
        const float dt = StepSeconds;
        for (var y = 1; y < Height - 1; y++)
            for (var x = 1; x < Width - 1; x++)
            {
                var i = y * Width + x;
                _curl[i] = (_v[i + 1] - _v[i - 1] - _u[i + Width] + _u[i - Width]) * 0.5f;
            }
        var gust = 26f * Wave(0.55, 0.3f) + 16f * Wave(1.7, 2.2f);
        for (var y = 2; y < Height - 2; y++)
        {
            var lift = 1 - y / (float)Height;
            // Remolinos grandes que suben con el aire: rompen la columna en lenguas.
            var roll = 210f * MathF.Sin(y * 0.115f + (float)(_time * 7.3 % (Math.PI * 2))) + 150f * MathF.Sin(y * 0.21f + (float)(_time * 11.9 % (Math.PI * 2)) + 1.3f);
            for (var x = 2; x < Width - 2; x++)
            {
                var i = y * Width + x;
                var heat = _heat[i];
                // Remolinos: devuelve los que la rejilla suaviza.
                var gx = (Math.Abs(_curl[i + 1]) - Math.Abs(_curl[i - 1])) * 0.5f;
                var gy = (Math.Abs(_curl[i + Width]) - Math.Abs(_curl[i - Width])) * 0.5f;
                var length = MathF.Sqrt(gx * gx + gy * gy) + 1e-3f;
                var swirl = _curl[i] * 11f * dt;
                _u[i] += gy / length * swirl + (gust * lift + roll * MathF.Sin(x * 0.085f + 2.4f * Wave(0.37, 4.4f))) * heat * dt;
                _v[i] += -gx / length * swirl - 360f * heat * dt;
                // El aire entra por los lados hacia la columna.
                var side = x / (float)Width - 0.495f;
                _u[i] += side * 60f * heat * dt;
                if (heat > 0.08f) _u[i] += (_random.NextSingle() - 0.5f) * 120f * dt;
                _u[i] *= 0.982f;
                _v[i] *= 0.982f;
            }
        }
    }

    private void Project()
    {
        for (var y = 1; y < Height - 1; y++)
            for (var x = 1; x < Width - 1; x++)
            {
                var i = y * Width + x;
                // El gas que arde se expande.
                _divergence[i] = 0.5f * (_u[i + 1] - _u[i - 1] + _v[i + Width] - _v[i - Width]) - (_heat[i] > 0.5f ? 3.4f : 0);
            }
        // Empieza en la presión anterior: con pocas pasadas basta.
        var p = _pressure;
        for (var pass = 0; pass < PressureSteps; pass++)
            for (var y = 1; y < Height - 1; y++)
            {
                var start = y * Width;
                for (var i = start + 1 + ((y + pass) & 1); i < start + Width - 1; i += 2)
                    p[i] += ((p[i - 1] + p[i + 1] + p[i - Width] + p[i + Width] - _divergence[i]) * 0.25f - p[i]) * 1.5f;
            }
        for (var y = 1; y < Height - 1; y++)
            for (var x = 1; x < Width - 1; x++)
            {
                var i = y * Width + x;
                _u[i] -= 0.5f * (p[i + 1] - p[i - 1]);
                _v[i] -= 0.5f * (p[i + Width] - p[i - Width]);
            }
    }

    private void Advect()
    {
        const float dt = StepSeconds;
        float total = 0;
        for (var y = 1; y < Height - 1; y++)
        {
            // Cerca de los bordes se apaga, para que nada llegue cortado.
            var height = 1 - y / (float)Height;
            var fade = Math.Min(1, 0.55f + y * 0.0135f);
            var cooling = 0.42f + 1.5f * height * height;
            for (var x = 1; x < Width - 1; x++)
            {
                var i = y * Width + x;
                var px = Math.Clamp(x - _u[i] * dt, 0.5f, Width - 1.5f);
                var py = Math.Clamp(y - _v[i] * dt, 0.5f, Height - 1.5f);
                int x0 = (int)px, y0 = (int)py;
                float fx = px - x0, fy = py - y0;
                var k = y0 * Width + x0;
                float a = (1 - fx) * (1 - fy), b = fx * (1 - fy), c = (1 - fx) * fy, d = fx * fy;
                _u2[i] = _u[k] * a + _u[k + 1] * b + _u[k + Width] * c + _u[k + Width + 1] * d;
                _v2[i] = _v[k] * a + _v[k + 1] * b + _v[k + Width] * c + _v[k + Width + 1] * d;
                var heat = _heat[k] * a + _heat[k + 1] * b + _heat[k + Width] * c + _heat[k + Width + 1] * d;
                // Se enfría siempre algo y, lo ya templado, más deprisa: las puntas se desprenden y desaparecen.
                heat = (heat - (cooling + 0.6f * (1 - heat)) * dt) * fade * Math.Min(1, 0.6f + 0.035f * Math.Min(x, Width - 1 - x));
                _heat2[i] = heat > 0 ? heat : 0;
                total += _heat2[i];
            }
        }
        (_u, _u2) = (_u2, _u);
        (_v, _v2) = (_v2, _v);
        (_heat, _heat2) = (_heat2, _heat);
        var light = Math.Clamp(total / 3300f, 0, 1.3f);
        Light += (light - Light) * 0.16f;
    }

    // La llama de detrás asoma donde la de delante no llega. En _past queda la temperatura propia; en _shown, lo que se ve.
    private void Blend()
    {
        var old = _past.AsSpan(_pastAt * Cells, Cells);
        for (var y = 0; y < Height; y++)
        {
            var line = y * Width;
            for (var x = 0; x < Width; x++)
            {
                var front = _heat[line + x];
                var back = old[line + Width - 1 - x] * BackHeat;
                var gap = Math.Max(0, 0.22f - Math.Abs(front - back));
                _shown[line + x] = Math.Max(front, back) + gap * gap * 0.5f * Math.Min(1, back * 5);
            }
        }
        _heat.AsSpan().CopyTo(old);
        _pastAt = (_pastAt + 1) % BackDelay;
    }

    private void MoveSparks()
    {
        const float dt = StepSeconds;
        for (var n = 0; n < _sparks.Length; n++)
        {
            ref var s = ref _sparks[n];
            if (s.Life <= 0)
            {
                // A rachas, como cuando cruje un tronco.
                var chance = (0.006f + (Wave(0.9, 7.7f) > 0.45f ? 0.05f : 0)) * Level;
                if (_random.NextSingle() > chance) continue;
                s = new Spark
                {
                    X = Width * (0.36f + 0.27f * _random.NextSingle()), Y = Height - 30 - 20 * _random.NextSingle(),
                    U = (_random.NextSingle() - 0.5f) * 50, V = -45 - 60 * _random.NextSingle(),
                    Life = 1, Fade = 0.45f + 0.7f * _random.NextSingle(), Size = 0.75f + 0.55f * _random.NextSingle()
                };
            }
            var i = Math.Clamp((int)s.Y, 1, Height - 2) * Width + Math.Clamp((int)s.X, 1, Width - 2);
            s.U += ((_u[i] - s.U) * 1.6f + (_random.NextSingle() - 0.5f) * 260) * dt;
            s.V += ((_v[i] - 14 - s.V) * 1.6f) * dt;
            s.X += s.U * dt;
            s.Y += s.V * dt;
            s.Life -= s.Fade * dt;
            if (s.X < 3 || s.X > Width - 4 || s.Y < 5 || s.Y > Height - 4) s.Life = 0;
        }
    }

    /// <summary>Pinta el fuego en BGRA con el alfa ya multiplicado, de <see cref="ImageWidth"/> por <see cref="ImageHeight"/>.</summary>
    public void Render(Span<uint> image)
    {
        // Ampliación suave en dos pasadas; el color se pone después, sobre la temperatura ya ampliada.
        for (var y = 0; y < Height; y++)
            for (var x = 0; x < ImageWidth; x++)
            {
                var (cell, a, b, c) = Weights(x, Width);
                var i = y * Width + cell;
                _row[y * ImageWidth + x] = _shown[i - 1] * a + _shown[i] * b + _shown[i + 1] * c;
            }
        for (var y = 0; y < ImageHeight; y++)
        {
            var (cell, a, b, c) = Weights(y, Height);
            var i = cell * ImageWidth;
            var line = y * ImageWidth;
            for (var x = 0; x < ImageWidth; x++)
            {
                var heat = _row[i - ImageWidth + x] * a + _row[i + x] * b + _row[i + ImageWidth + x] * c;
                var color = Palette[Math.Min((int)(heat * 511), Palette.Length - 1)];
                if (color != 0 && _mask is not null) color = Dim(color, _mask[line + x]);
                image[line + x] = color;
            }
        }
        foreach (ref var s in _sparks.AsSpan()) if (s.Life > 0) DrawSpark(image, s);
    }

    private static (int Cell, float A, float B, float C) Weights(int pixel, int size)
    {
        var at = (pixel + 0.5f) / Scale;
        var cell = Math.Clamp((int)at, 1, size - 2);
        var t = Math.Clamp(at - cell, 0, 1);
        return (cell, 0.5f * (1 - t) * (1 - t), 0.5f + t * (1 - t), 0.5f * t * t);
    }

    private static uint Dim(uint color, float amount)
    {
        if (amount >= 0.999f) return color;
        var k = (uint)(Math.Max(0, amount) * 256);
        return ((color & 0x00FF00FF) * k >> 8 & 0x00FF00FF) | ((color >> 8 & 0x00FF00FF) * k & 0xFF00FF00);
    }

    private static void DrawSpark(Span<uint> image, in Spark s)
    {
        // Una estela corta en la dirección en que se mueve.
        var strength = Math.Min(1, s.Life * 2.2f);
        for (var n = 0; n < 4; n++)
        {
            var cx = (s.X - s.U * StepSeconds * 0.28f * n) * Scale;
            var cy = (s.Y - s.V * StepSeconds * 0.28f * n) * Scale;
            var power = strength * (1 - n * 0.22f);
            for (var y = Math.Max(0, (int)cy - 4); y <= Math.Min(ImageHeight - 1, (int)cy + 4); y++)
                for (var x = Math.Max(0, (int)cx - 4); x <= Math.Min(ImageWidth - 1, (int)cx + 4); x++)
                {
                    float dx = x - cx, dy = y - cy;
                    var a = power * MathF.Exp(-(dx * dx + dy * dy) / (s.Size * s.Size * 1.3f));
                    if (a < 0.02f) continue;
                    ref var pixel = ref image[y * ImageWidth + x];
                    pixel = Over(pixel, Pack(a, a * (0.42f + 0.3f * s.Life), a * 0.2f * s.Life, a));
                }
        }
    }

    private static uint Over(uint under, uint over)
    {
        var rest = 256 - (over >> 24) - (over >> 31);
        return over + (((under & 0x00FF00FF) * rest >> 8 & 0x00FF00FF) | ((under >> 8 & 0x00FF00FF) * rest & 0xFF00FF00));
    }

    // De transparente a rojo oscuro, naranja, amarillo y casi blanco. El rojo es estrecho: los bordes quedan definidos.
    private static uint[] CreatePalette()
    {
        ReadOnlySpan<(float Heat, float R, float G, float B, float A)> stops =
        [
            (0.00f, 0, 0, 0, 0), (0.10f, 0, 0, 0, 0), (0.17f, 0.36f, 0.05f, 0.01f, 0.30f), (0.26f, 0.80f, 0.20f, 0.03f, 0.72f),
            (0.38f, 0.97f, 0.42f, 0.06f, 0.90f), (0.54f, 1f, 0.64f, 0.16f, 0.96f), (0.72f, 1f, 0.82f, 0.38f, 1f), (0.95f, 1f, 0.94f, 0.70f, 1f), (1.5f, 1f, 0.97f, 0.84f, 1f)
        ];
        var palette = new uint[640];
        for (var i = 0; i < palette.Length; i++)
        {
            var heat = i / 511f;
            var n = 1;
            while (n < stops.Length - 1 && stops[n].Heat < heat) n++;
            var (from, to) = (stops[n - 1], stops[n]);
            var t = Math.Clamp((heat - from.Heat) / (to.Heat - from.Heat), 0, 1);
            var a = from.A + (to.A - from.A) * t;
            palette[i] = Pack((from.R + (to.R - from.R) * t) * a, (from.G + (to.G - from.G) * t) * a, (from.B + (to.B - from.B) * t) * a, a);
        }
        return palette;
    }

    private static uint Pack(float r, float g, float b, float a) =>
        (uint)(Math.Clamp(a, 0, 1) * 255) << 24 | (uint)(Math.Clamp(r, 0, 1) * 255) << 16 | (uint)(Math.Clamp(g, 0, 1) * 255) << 8 | (uint)(Math.Clamp(b, 0, 1) * 255);

    private float Wave(double speed, float phase) =>
        (float)(Math.Sin(_time * speed + phase) * 0.55 + Math.Sin(_time * speed * 1.73 + phase * 2.1) * 0.3 + Math.Sin(_time * speed * 0.41 + phase * 3.3) * 0.15);

    private struct Spark { public float X, Y, U, V, Life, Fade, Size; }
}
