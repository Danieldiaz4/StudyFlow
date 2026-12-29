using System.Globalization;
using StudyFlow.Resources.Strings;
using StudyFlow.Services;
using StudyFlow.ViewModel;
using GraphicsFont = Microsoft.Maui.Graphics.Font;

namespace StudyFlow.Views;

/// <summary>
/// Dibujo del calendario: cada día es una hoja de papel; lo estudiado la calienta como la luz de un flexo y los bloques son
/// lomos de libro, marcas lisas con el color de su tema. Pendiente, solo el contorno; a medias, lleno hasta donde se
/// llegó; hecho, lleno. Nada depende solo del color: los minutos van escritos y la descripción del día lo dice todo.
/// </summary>
public sealed class MonthCalendarDrawable : IDrawable
{
    internal const int Columns = 7;
    /// <summary>Por debajo no caben los minutos junto al número: las celdas llevan solo el número y las marcas.</summary>
    internal const double CompactWidth = 570;
    internal const int MaxBooks = 4;
    private const float Radius = 8;

    private static readonly GraphicsFont Bold = new("Segoe UI", 600);
    private static readonly GraphicsFont Regular = new("Segoe UI", 400);

    public IReadOnlyList<WeekPlanDay> Days { get; set; } = [];
    public DateTime Month { get; set; }
    public DateTime SelectedDate { get; set; }
    public bool IsDark { get; set; }
    public bool IsCompact { get; set; }
    public float TextScale { get; set; } = 1;
    public float RowHeight { get; set; } = 60;
    /// <summary>Fila de los nombres de los días.</summary>
    public float HeaderHeight => 24 * TextScale;

    private float NumberSize => 21 * TextScale;
    private float Gap => IsCompact ? 4 : 6;

    /// <summary>Hoja del día <paramref name="index"/>, sin la separación con las demás.</summary>
    public RectF Cell(int index, float width)
    {
        var column = (width + Gap) / Columns;
        return new RectF(index % Columns * column, HeaderHeight + index / Columns * RowHeight, column - Gap, RowHeight - Gap);
    }

    /// <summary>Calor de la hoja según lo estudiado: 0 (nada) a 3 (hora y media o más).</summary>
    internal static int Warmth(int seconds) => StudyStatsService.ToMinutes(seconds) switch { <= 0 => 0, < 30 => 1, < 90 => 2, _ => 3 };

    public void Draw(ICanvas canvas, RectF dirtyRect)
    {
        if (Days.Count == 0) return;
        canvas.Antialias = true;
        var width = dirtyRect.Width;
        var format = CultureInfo.CurrentCulture.DateTimeFormat;
        canvas.Font = Regular;
        canvas.FontSize = 12 * TextScale;
        canvas.FontColor = Palette("Muted");
        for (var i = 0; i < Columns; i++)
        {
            var cell = Cell(i, width);
            canvas.DrawString(format.GetAbbreviatedDayName(Days[i].Date.DayOfWeek).TrimEnd('.'), cell.X, 0, cell.Width, HeaderHeight - 4,
                HorizontalAlignment.Center, VerticalAlignment.Center);
        }
        for (var i = 0; i < Days.Count; i++) DrawDay(canvas, Days[i], Cell(i, width));
    }

    private void DrawDay(ICanvas canvas, WeekPlanDay day, RectF cell)
    {
        var isOther = day.Date.Year != Month.Year || day.Date.Month != Month.Month;
        var warmth = Warmth(day.StudiedSeconds);
        canvas.SaveState();
        // Los días de otro mes, sin hoja: solo el número y sus libros, atenuados.
        if (!isOther)
        {
            canvas.FillColor = Paper(warmth);
            canvas.FillRoundedRectangle(cell, Radius);
            canvas.StrokeSize = 1;
            canvas.StrokeColor = warmth == 0 ? Palette("Line") : Mix(Paper(warmth), Palette("Accent"), 0.35f);
            canvas.DrawRoundedRectangle(cell.Inflate(-0.5f, -0.5f), Radius);
        }
        if (day.Date == SelectedDate)
        {
            canvas.StrokeSize = 2;
            canvas.StrokeColor = Palette("Brand");
            canvas.DrawRoundedRectangle(cell.Inflate(-1, -1), Radius);
        }

        DrawNumber(canvas, day, cell, isOther);
        if (IsCompact)
        {
            DrawMarks(canvas, day, cell, isOther);
            canvas.RestoreState();
            return;
        }
        if (day.HasStudied) DrawStudied(canvas, day, cell);
        if (day.Blocks.Count > 0)
        {
            if (isOther) canvas.Alpha = 0.55f;
            DrawBooks(canvas, day.Blocks, cell);
        }
        canvas.RestoreState();
    }

    private void DrawNumber(ICanvas canvas, WeekPlanDay day, RectF cell, bool isOther)
    {
        var size = NumberSize;
        var box = new RectF(IsCompact ? cell.Center.X - size / 2 : cell.X + 4, cell.Y + 4, size, size);
        if (day.IsToday)
        {
            canvas.FillColor = Palette("Brand");
            canvas.FillRoundedRectangle(box, size / 2);
        }
        canvas.Font = Bold;
        canvas.FontSize = 13 * TextScale;
        canvas.FontColor = day.IsToday ? Palette("OnBrand") : isOther ? Palette("Muted") : Palette("Text");
        canvas.DrawString(day.Number, box.X, box.Y, box.Width, box.Height, HorizontalAlignment.Center, VerticalAlignment.Center);
    }

    private void DrawStudied(ICanvas canvas, WeekPlanDay day, RectF cell)
    {
        canvas.Font = Regular;
        canvas.FontSize = 12 * TextScale;
        canvas.FontColor = Palette(day.Date.Month == Month.Month ? "Text" : "Muted");
        var left = cell.X + 28 * TextScale;
        canvas.DrawString(CellDuration(StudyStatsService.ToMinutes(day.StudiedSeconds)), left, cell.Y + 4, cell.Right - left - 7, NumberSize,
            HorizontalAlignment.Right, VerticalAlignment.Center);
    }

    /// <summary>Como <see cref="StudyStatsService.FormatDuration"/>, pero sin «min» detrás de las horas: «1 h 20».</summary>
    internal static string CellDuration(int minutes) => minutes < 60 || minutes % 60 == 0 ? StudyStatsService.FormatDuration(minutes)
        : string.Format(CultureInfo.CurrentCulture, AppResources.Calendar_CellHours, minutes / 60, minutes % 60);

    // --- Bloques ---

    private void DrawBooks(ICanvas canvas, IReadOnlyList<WeekPlanBlock> blocks, RectF cell)
    {
        var bottom = cell.Bottom - 7;
        // Debajo del número y sin estirarse en las celdas altas.
        var room = Math.Min(24, bottom - cell.Y - 4 - NumberSize - 2);
        if (room < 8) return;

        var shown = Math.Min(blocks.Count, MaxBooks);
        var x = cell.X + 9;
        for (var i = 0; i < shown; i++)
        {
            var (width, height) = BookSize(blocks[i], room);
            DrawBook(canvas, blocks[i], new RectF(x, bottom - height, width, height));
            x += width + 3;
        }
        if (blocks.Count <= shown) return;
        canvas.Font = Bold;
        canvas.FontSize = 12 * TextScale;
        canvas.FontColor = Palette("Text");
        canvas.DrawString(string.Format(CultureInfo.CurrentCulture, AppResources.Calendar_MoreBlocks, blocks.Count - shown), x + 2, bottom - 17 * TextScale,
            Math.Max(0, cell.Right - x - 4), 17 * TextScale, HorizontalAlignment.Left, VerticalAlignment.Center);
    }

    /// <summary>Un bloque más largo es algo más ancho y más alto.</summary>
    private static (float Width, float Height) BookSize(WeekPlanBlock block, float room)
    {
        var minutes = block.Progress.Block.Minutes;
        var length = Math.Min(1, minutes / 120f);
        return (6 + 4 * length, room * (0.8f + 0.2f * length));
    }

    private void DrawBook(ICanvas canvas, WeekPlanBlock block, RectF book)
    {
        var ink = Ink(block);
        var edge = book.Inflate(-0.75f, -0.75f);
        if (block.IsDone)
        {
            canvas.FillColor = ink;
            canvas.FillRoundedRectangle(book, 2.5f);
            return;
        }
        canvas.FillColor = Palette("Surface");
        canvas.FillRoundedRectangle(edge, 2.5f);
        if (block.IsPartial)
        {
            var filled = book.Height * (float)block.Fraction;
            canvas.FillColor = ink;
            canvas.FillRectangle(edge.X, book.Bottom - filled, edge.Width, filled);
        }
        canvas.StrokeSize = 1.5f;
        canvas.StrokeColor = ink;
        canvas.DrawRoundedRectangle(edge, 2.5f);
    }

    // Celda estrecha: una raya por bloque y, sin bloques, un punto si se estudió.
    private void DrawMarks(ICanvas canvas, WeekPlanDay day, RectF cell, bool isOther)
    {
        var shown = Math.Min(day.Blocks.Count, MaxBooks);
        var y = cell.Bottom - 6;
        if (shown == 0)
        {
            if (!day.HasStudied) return;
            canvas.FillColor = Palette("AccentText");
            canvas.FillCircle(cell.Center.X, y - 4, 2.5f);
            return;
        }
        const float width = 5, height = 11, gap = 2;
        if (isOther) canvas.Alpha = 0.55f;
        var x = cell.Center.X - (shown * (width + gap) - gap) / 2;
        for (var i = 0; i < shown; i++, x += width + gap) DrawMark(canvas, day.Blocks[i], new RectF(x, y - height, width, height));
    }

    private void DrawMark(ICanvas canvas, WeekPlanBlock block, RectF mark)
    {
        var ink = Ink(block);
        canvas.FillColor = block.IsDone ? ink : Palette("Surface");
        canvas.FillRoundedRectangle(mark, 1.5f);
        canvas.StrokeSize = 1.25f;
        canvas.StrokeColor = ink;
        canvas.DrawRoundedRectangle(mark.Inflate(-0.6f, -0.6f), 1.5f);
    }

    // --- Color ---

    // El color de su tema; sin terminar en un día pasado, gris.
    private Color Ink(WeekPlanBlock block) => block.IsMissed ? Mix(Paper(0), Palette("Muted"), 0.75f) : Palette($"Avatar{block.ColorIndex}Text");

    private Color Paper(int warmth) => Mix(Palette(IsDark ? "Surface2" : "Bg"), Palette("Accent"), warmth switch { 0 => 0, 1 => 0.09f, 2 => 0.18f, _ => 0.29f });

    private static Color Mix(Color from, Color to, float amount) => new(
        from.Red + (to.Red - from.Red) * amount, from.Green + (to.Green - from.Green) * amount, from.Blue + (to.Blue - from.Blue) * amount);

    private Color Palette(string token) =>
        Application.Current?.Resources.TryGetValue(token + (IsDark ? "Dark" : "Light"), out var value) == true && value is Color color ? color : Colors.Gray;
}
