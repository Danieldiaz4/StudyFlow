namespace StudyFlow.Helpers;

/// <summary>
/// Lo que no se mueve de la hoguera: suelo, piedras y leña, pintados una vez píxel a píxel. Hay dos imágenes, con brasas y con el
/// fuego vivo; la vista las mezcla según la luz del fuego y así la luz tiembla sobre todo. Lógica pura, sin MAUI.
/// Medidas en unidades de escena: x crece a la derecha, y hacia abajo, con el 0 en el centro del fuego, a ras de suelo.
/// </summary>
public static class CampfireScene
{
    public const float Left = -8, Right = 8, Top = -5.9f, Bottom = 3.1f;
    /// <summary>Sitio de la imagen de <see cref="FireSimulation"/> en la escena.</summary>
    public const float FireLeft = -2.65f, FireTop = -5.72f, FireWidth = 5.35f, FireHeight = FireWidth * FireSimulation.Height / FireSimulation.Width;

    private readonly record struct Log(float X1, float Y1, float X2, float Y2, float Radius, float Seed, bool Front);
    private readonly record struct Stone(float X, float Y, float W, float H, float Seed);
    private struct Rgb(float r, float g, float b)
    {
        public float R = r, G = g, B = b;
        public static Rgb operator *(Rgb c, float k) => new(c.R * k, c.G * k, c.B * k);
        public static Rgb operator +(Rgb a, Rgb b) => new(a.R + b.R, a.G + b.G, a.B + b.B);
        public static Rgb Mix(Rgb a, Rgb b, float t) => a * (1 - t) + b * t;
    }

    private static readonly Rgb FireLight = new(1f, 0.46f, 0.14f);
    private static readonly Rgb EmberLight = new(1f, 0.27f, 0.05f);

    // De atrás adelante.
    private static readonly Log[] Logs =
    [
        new(-1.75f, 0.06f, 0.75f, -0.62f, 0.25f, 3, false), new(1.8f, 0.0f, -0.65f, -0.66f, 0.24f, 11, false),
        new(-2.2f, 0.42f, 0.95f, 0.02f, 0.29f, 23, true), new(2.3f, 0.5f, -0.75f, 0.2f, 0.27f, 37, true),
        new(-1.05f, 0.74f, 1.2f, 0.56f, 0.2f, 51, true)
    ];
    private static readonly Stone[] Stones =
    [
        new(-2.75f, -0.1f, 0.62f, 0.4f, 1), new(2.85f, -0.08f, 0.66f, 0.42f, 2), new(-3.15f, 0.42f, 0.66f, 0.46f, 3), new(3.2f, 0.46f, 0.62f, 0.44f, 4),
        new(-2.6f, 0.98f, 0.74f, 0.5f, 5), new(2.62f, 1.02f, 0.72f, 0.48f, 6), new(-1.55f, 1.3f, 0.78f, 0.5f, 7), new(1.5f, 1.34f, 0.76f, 0.5f, 8),
        new(-0.45f, 1.46f, 0.66f, 0.46f, 9), new(0.55f, 1.48f, 0.64f, 0.44f, 10)
    ];

    /// <summary>Pinta la escena en BGRA opaco. <paramref name="level"/>: 0 con brasas, 1 con el fuego vivo.</summary>
    public static void Paint(uint[] image, int width, int height, float level) => Parallel.For(0, height, row =>
    {
        var pixel = (Right - Left) / width;
        var y = Top + (row + 0.5f) * (Bottom - Top) / height;
        for (var column = 0; column < width; column++)
        {
            var x = Left + (column + 0.5f) * pixel;
            image[row * width + column] = Pack(Shade(x, y, level, pixel) * Edge(x, y), row * 7919 + column * 104729);
        }
    });

    /// <summary>Lo que deja ver del fuego la leña de delante, para <see cref="FireSimulation"/>.</summary>
    public static float[] CreateFireMask()
    {
        var mask = new float[FireSimulation.ImageWidth * FireSimulation.ImageHeight];
        var pixel = FireWidth / FireSimulation.ImageWidth;
        for (var row = 0; row < FireSimulation.ImageHeight; row++)
            for (var column = 0; column < FireSimulation.ImageWidth; column++)
            {
                float x = FireLeft + (column + 0.5f) * pixel, y = FireTop + (row + 0.5f) * pixel, cover = 0;
                foreach (var log in Logs)
                {
                    if (!log.Front) continue;
                    var (distance, _, across, _) = Measure(log, x, y);
                    // El borde de arriba del tronco también arde: se tapa poco a poco.
                    cover = Math.Max(cover, Smooth(0.01f, -0.09f, distance) * Smooth(-1.05f, 0.05f, across));
                }
                mask[row * FireSimulation.ImageWidth + column] = 1 - cover;
            }
        return mask;
    }

    private static Rgb Shade(float x, float y, float level, float pixel)
    {
        var color = Background(x, y, level);
        foreach (var log in Logs) if (!log.Front) color = PaintLog(color, log, x, y, level, pixel);
        color = Coals(color, x, y, level);
        foreach (var log in Logs) if (log.Front) color = PaintLog(color, log, x, y, level, pixel);
        foreach (var stone in Stones) color = PaintStone(color, stone, x, y, level, pixel);
        // Resplandor en el aire, por delante de todo.
        float gx = x / 1.25f, gy = (y + 1.5f) / 1.45f;
        var haze = MathF.Exp(-(gx * gx + gy * gy) / 5.2f) * 0.17f + MathF.Exp(-(gx * gx + gy * gy) / 1.3f) * 0.12f;
        return color + FireLight * (haze * level * level);
    }

    private static Rgb Background(float x, float y, float level)
    {
        // Suelo de tierra desde el horizonte; detrás, noche.
        const float horizon = -0.75f;
        var ground = Smooth(horizon - 0.35f, horizon + 0.5f, y);
        if (ground <= 0) return new Rgb(0.004f, 0.0035f, 0.004f);
        var depth = 1 / (y - horizon + 1.15f);
        float u = x * depth * 2.4f, v = depth * 9;
        var soil = Fbm(u * 2.2f, v * 2.2f, 5);
        var grit = Fbm(u * 11, v * 11, 3);
        var slope = Fbm(u * 2.2f, v * 2.2f + 0.12f, 5) - soil;
        var d2 = x * x * 0.55f + (y - 0.45f) * (y - 0.45f) * 3.4f;
        var light = level * 3.2f / (1 + d2 * 0.62f) + 0.5f / (1 + d2 * 1.4f);
        var albedo = Rgb.Mix(new Rgb(0.2f, 0.14f, 0.1f), new Rgb(0.42f, 0.31f, 0.22f), soil) * (0.55f + 0.8f * grit);
        var lit = light * Math.Clamp(0.75f + slope * 5f, 0.15f, 1.7f);
        // Ceniza y tierra quemada bajo la leña.
        var ash = MathF.Exp(-(x * x * 0.24f + (y - 0.6f) * (y - 0.6f) * 2.4f));
        albedo = Rgb.Mix(albedo, new Rgb(0.17f, 0.15f, 0.14f) * (0.5f + grit), ash * 0.85f);
        return Rgb.Mix(new Rgb(0.004f, 0.0035f, 0.004f), new Rgb(albedo.R * lit * FireLight.R, albedo.G * lit * FireLight.G * 1.15f, albedo.B * lit * FireLight.B * 1.5f), ground);
    }

    // Lecho de brasas entre los troncos de atrás y los de delante.
    private static Rgb Coals(Rgb under, float x, float y, float level)
    {
        var shape = MathF.Exp(-(x * x * 0.62f + (y - 0.36f) * (y - 0.36f) * 9f));
        if (shape < 0.03f) return under;
        var (edge, id) = Cells(x * 5.2f, y * 7.5f);
        var cover = Smooth(0.16f, 0.42f, shape);
        var heat = shape * (0.45f + 0.85f * id) * (0.72f + 0.4f * level);
        var crack = Smooth(0.24f, 0.02f, edge);
        var coal = new Rgb(0.05f, 0.035f, 0.03f) + EmberLight * (heat * (0.32f + 0.5f * edge)) + new Rgb(1f, 0.5f, 0.12f) * (heat * heat * crack * 0.95f);
        return Rgb.Mix(under, coal, cover);
    }

    // Distancia al borde (negativa dentro), posición a lo largo (0 a 1), a lo ancho (−1 a 1) y tapa del corte.
    private static (float Distance, float Along, float Across, float Length) Measure(in Log log, float x, float y)
    {
        float dx = log.X2 - log.X1, dy = log.Y2 - log.Y1;
        var length = MathF.Sqrt(dx * dx + dy * dy);
        float nx = dx / length, ny = dy / length;
        var along = (x - log.X1) * nx + (y - log.Y1) * ny;
        var across = (x - log.X1) * -ny + (y - log.Y1) * nx;
        if (nx < 0) across = -across;
        var wobble = log.Radius * (1 + 0.09f * (Fbm(along * 2.3f + log.Seed, log.Seed, 3) - 0.5f) * 2);
        var outside = Math.Max(-along, along - length);
        return (Math.Max(Math.Abs(across) - wobble, outside), along / length, across / wobble, length);
    }

    private static Rgb PaintLog(Rgb under, in Log log, float x, float y, float level, float pixel)
    {
        // Corte redondo en el extremo de fuera.
        var side = MathF.Sign(log.X1);
        float ex = (x - log.X1) / (log.Radius * 0.52f), ey = (y - log.Y1) / (log.Radius * 0.99f);
        var end = MathF.Sqrt(ex * ex + ey * ey);
        var (distance, t, across, length) = Measure(log, x, y);
        var body = Smooth(pixel * 0.7f, -pixel * 0.7f, distance);
        var cap = Smooth(1 + pixel * 3f, 1 - pixel * 3f, end);
        if (body <= 0 && cap <= 0) return under;

        var charred = Smooth(0.18f, 0.55f, t);
        var along = t * length;
        var bark = Fbm(along * 2.6f + log.Seed * 3.1f, across * 3.4f + log.Seed, 5);
        var ridges = Fbm(along * 1.5f + log.Seed, across * 7.5f + bark * 1.4f, 4);
        var bump = Fbm(along * 2.6f + log.Seed * 3.1f, across * 3.4f + log.Seed + 0.25f, 5) - bark;
        // La luz llega desde el fuego: por arriba y por el lado del centro.
        var up = Math.Clamp(-across, -1, 1);
        var facing = Math.Clamp(0.34f + 0.62f * up + 0.9f * bump + (ridges - 0.5f) * 0.75f, 0.02f, 1.25f);
        var near = 1 / (1 + (x * x + y * y) * 0.2f);
        var wood = Rgb.Mix(Rgb.Mix(new Rgb(0.2f, 0.12f, 0.075f), new Rgb(0.5f, 0.32f, 0.19f), ridges), new Rgb(0.05f, 0.042f, 0.04f), charred * 0.86f);
        var light = facing * near * (0.5f + 3.0f * level);
        var color = new Rgb(wood.R * light, wood.G * light * 0.62f, wood.B * light * 0.34f) + wood * 0.012f;
        // Madera quemada: placas de carbón con las grietas al rojo.
        var (edge, id) = Cells(along * 4.6f + log.Seed + 0.5f * bark, across * 2.1f + log.Seed + 0.9f * ridges);
        var patch = Smooth(0.36f, 0.6f, Fbm(along * 2.1f + log.Seed * 1.7f, across * 1.1f + log.Seed, 3));
        var crack = Smooth(0.03f + 0.09f * patch, 0.0f, edge);
        var heat = charred * Smooth(1.05f, 0.7f, t + 0.12f * id) * (0.12f + 0.95f * patch);
        var glow = heat * (0.62f + 0.38f * level);
        color = color * (1 - crack * charred * 0.6f) + EmberLight * (glow * crack * 1.15f) + EmberLight * (glow * glow * Smooth(0.45f, 0f, edge) * 0.32f)
            + new Rgb(1f, 0.55f, 0.16f) * (glow * glow * crack * 0.42f);
        // Ceniza clara en las aristas.
        color += new Rgb(0.2f, 0.17f, 0.15f) * (charred * Smooth(0.62f, 0.8f, ridges) * light * 0.55f);
        var result = Rgb.Mix(under, color, body);

        if (cap > 0)
        {
            var rings = 0.5f + 0.5f * MathF.Sin((end + 0.12f * Fbm(ex * 1.4f + log.Seed, ey * 1.4f, 3)) * 24);
            var cut = Rgb.Mix(new Rgb(0.46f, 0.28f, 0.15f), new Rgb(0.7f, 0.47f, 0.27f), rings * 0.6f + 0.4f * Fbm(ex * 5, ey * 5 + log.Seed, 3)) * (end > 0.86f ? 0.4f : 1);
            // Mira hacia fuera: solo recibe luz rebotada y del borde de dentro.
            var rim = (0.3f + 0.3f * Math.Clamp(-ex * side, -1, 1) - 0.16f * ey) * near * (0.4f + 2.5f * level);
            result = Rgb.Mix(result, new Rgb(cut.R * rim, cut.G * rim * 0.66f, cut.B * rim * 0.4f), cap);
        }
        return result;
    }

    private static Rgb PaintStone(Rgb under, in Stone stone, float x, float y, float level, float pixel)
    {
        float sx = (x - stone.X) / stone.W, sy = (y - stone.Y) / stone.H;
        var angle = MathF.Atan2(sy, sx);
        // Sombra en el suelo, hacia fuera.
        var shadow = MathF.Exp(-(MathF.Pow(sx - MathF.Sign(stone.X) * 0.25f, 2) * 1.5f + MathF.Pow(sy - 0.75f, 2) * 6)) * 0.75f;
        var shape = 1 + 0.2f * (Fbm(MathF.Cos(angle) * 1.4f + stone.Seed * 7, MathF.Sin(angle) * 1.4f + stone.Seed, 3) - 0.5f) * 2;
        // Más plana por abajo.
        var r = MathF.Sqrt(sx * sx + sy * sy * (sy > 0 ? 1.5f : 1)) / shape;
        var body = Smooth(1 + pixel * 2f, 1 - pixel * 2f, r);
        under *= 1 - shadow * (1 - body);
        if (body <= 0) return under;
        var rough = Fbm(x * 3.4f + stone.Seed * 5, y * 4.2f, 5);
        float bx = Fbm(x * 3.4f + stone.Seed * 5 + 0.14f, y * 4.2f, 5) - rough, by = Fbm(x * 3.4f + stone.Seed * 5, y * 4.2f + 0.14f, 5) - rough;
        var nz = MathF.Sqrt(Math.Max(0, 1 - Math.Min(1, r * r)));
        float nx = sx - bx * 3.2f, ny = sy - by * 3.2f;
        // Hacia el fuego, que está detrás de las piedras de delante: solo les da en el canto de arriba.
        float lx = -stone.X, ly = -0.75f - stone.Y, lz = stone.Y > 0.9f ? -0.55f : 0.35f;
        var inverse = 1 / MathF.Sqrt(lx * lx + ly * ly + lz * lz);
        var facing = Math.Max(0, (nx * lx + ny * ly + nz * lz) * inverse);
        var light = (facing * 1.05f + 0.035f) * (0.4f + 2.2f * level) / (1 + (stone.X * stone.X + stone.Y * stone.Y) * 0.09f);
        var rock = Rgb.Mix(new Rgb(0.2f, 0.18f, 0.17f), new Rgb(0.52f, 0.47f, 0.43f), rough) * (0.7f + 0.6f * Fbm(x * 15, y * 15 + stone.Seed, 3));
        return Rgb.Mix(under, new Rgb(rock.R * light, rock.G * light * 0.56f, rock.B * light * 0.28f) + rock * 0.008f, body);
    }

    // Los bordes se funden en negro: la ventana puede tener cualquier forma.
    private static float Edge(float x, float y) =>
        Smooth(8f, 4.6f, Math.Abs(x)) * Smooth(Top, Top + 1.6f, y) * Smooth(Bottom, Bottom - 1.7f, y);

    private static float Smooth(float from, float to, float value)
    {
        var t = Math.Clamp((value - from) / (to - from), 0, 1);
        return t * t * (3 - 2 * t);
    }

    private static float Fbm(float x, float y, int octaves)
    {
        float sum = 0, amplitude = 0.5f, total = 0;
        for (var i = 0; i < octaves; i++)
        {
            sum += Noise(x, y) * amplitude;
            total += amplitude;
            amplitude *= 0.5f;
            (x, y) = (x * 1.62f + y * 1.18f + 5.3f, y * 1.62f - x * 1.18f + 9.1f);
        }
        return sum / total;
    }

    private static float Noise(float x, float y)
    {
        int ix = (int)MathF.Floor(x), iy = (int)MathF.Floor(y);
        float fx = x - ix, fy = y - iy;
        fx = fx * fx * (3 - 2 * fx);
        fy = fy * fy * (3 - 2 * fy);
        var top = Hash(ix, iy) + (Hash(ix + 1, iy) - Hash(ix, iy)) * fx;
        var bottom = Hash(ix, iy + 1) + (Hash(ix + 1, iy + 1) - Hash(ix, iy + 1)) * fx;
        return top + (bottom - top) * fy;
    }

    // Placas irregulares: distancia a la grieta más cercana y un valor propio de cada placa.
    private static (float Edge, float Id) Cells(float x, float y)
    {
        int ix = (int)MathF.Floor(x), iy = (int)MathF.Floor(y);
        float first = 9, second = 9, id = 0;
        for (var j = iy - 1; j <= iy + 1; j++)
            for (var i = ix - 1; i <= ix + 1; i++)
            {
                float dx = i + 0.15f + 0.7f * Hash(i, j) - x, dy = j + 0.15f + 0.7f * Hash(i + 57, j - 31) - y;
                var d = MathF.Sqrt(dx * dx + dy * dy);
                if (d < first) (second, first, id) = (first, d, Hash(i - 19, j + 83));
                else if (d < second) second = d;
            }
        return (second - first, id);
    }

    private static float Hash(int x, int y)
    {
        var h = unchecked((uint)(x * 374761393 + y * 668265263));
        h = unchecked((h ^ h >> 13) * 1274126177);
        return ((h ^ h >> 16) & 0xFFFFFF) / 16777216f;
    }

    private static uint Pack(Rgb c, int seed)
    {
        // Un poco de grano: sin él, los degradados oscuros hacen escalones.
        var grain = (Hash(seed, seed >> 7) - 0.5f) / 255f;
        return 0xFF000000 | Tone(c.R, grain) << 16 | Tone(c.G, grain) << 8 | Tone(c.B, grain);
    }

    private static uint Tone(float value, float grain) =>
        (uint)(Math.Clamp(MathF.Pow(1 - MathF.Exp(-Math.Max(0, value) * 1.55f), 0.8f) + grain, 0, 1) * 255);
}
