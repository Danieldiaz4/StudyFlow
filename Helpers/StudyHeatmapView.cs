using System.Globalization;
using StudyFlow.Resources.Strings;
using StudyFlow.Services;

namespace StudyFlow.Helpers;

/// <summary>Una sola superficie, sin una vista ni un gesto por día. La fecha seleccionada se muestra fuera del dibujo.</summary>
public sealed class StudyHeatmapView : GraphicsView, IDrawable
{
    private const float Left = 20, Top = 22, MonthLabelWidth = 34, MonthLabelSpacing = 36;
    public static readonly BindableProperty MapProperty = BindableProperty.Create(
        nameof(Map), typeof(StudyHeatmap), typeof(StudyHeatmapView), propertyChanged: Redraw);
    public static readonly BindableProperty BrandProperty = ColorProperty(nameof(Brand));
    public static readonly BindableProperty TrackProperty = ColorProperty(nameof(Track));
    public static readonly BindableProperty InkProperty = ColorProperty(nameof(Ink));
    public static readonly BindableProperty AccentProperty = ColorProperty(nameof(Accent));
    private DateTime? _selected;

    public StudyHeatmap? Map { get => (StudyHeatmap?)GetValue(MapProperty); set => SetValue(MapProperty, value); }
    public Color Brand { get => (Color)GetValue(BrandProperty); set => SetValue(BrandProperty, value); }
    public Color Track { get => (Color)GetValue(TrackProperty); set => SetValue(TrackProperty, value); }
    public Color Ink { get => (Color)GetValue(InkProperty); set => SetValue(InkProperty, value); }
    public Color Accent { get => (Color)GetValue(AccentProperty); set => SetValue(AccentProperty, value); }
    public string Detail { get; private set; } = string.Empty;
    public bool IsCompact { get; private set; }

    private static BindableProperty ColorProperty(string name) =>
        BindableProperty.Create(name, typeof(Color), typeof(StudyHeatmapView), Colors.Transparent, propertyChanged: Redraw);

    public StudyHeatmapView()
    {
        Drawable = this;
        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, args) => Inspect(args.GetPosition(this));
        GestureRecognizers.Add(tap);
#if WINDOWS
        MoveHoverInteraction += (_, args) =>
        {
            if (args.Touches is [var point, ..]) Inspect(new Point(point.X, point.Y));
        };
        EndHoverInteraction += (_, _) => SelectDay(Map?.Today);
#endif
    }

    private static void Redraw(BindableObject bindable, object oldValue, object newValue)
    {
        var view = (StudyHeatmapView)bindable;
        if (newValue is StudyHeatmap || oldValue is StudyHeatmap)
        {
            view._selected = null;
            view.SelectDay(view.Map?.Today);
        }
        view.Invalidate();
    }

    protected override void OnSizeAllocated(double width, double height)
    {
        base.OnSizeAllocated(width, height);
        // Antes de la primera medida el ancho es -1: todavía no se sabe si toca el modo compacto.
        if (width <= 0) return;
        var compact = width < 500;
        if (IsCompact == compact) return;
        IsCompact = compact;
        OnPropertyChanged(nameof(IsCompact));
        SelectDay(Map?.Today);
        Invalidate();
    }

    private int Columns => IsCompact ? 26 : StudyHeatmap.Weeks;
    private float Pitch => ((float)Width - Left) / Columns;
    private float RowHeight => ((float)Height - Top - 26) / 7;
    private DateTime Start => Map!.FirstMonday.AddDays(7 * (StudyHeatmap.Weeks - Columns));

    private void Inspect(Point? position)
    {
        if (Map is null || position is not { } p || Pitch <= 0 || RowHeight <= 0) return;
        var col = (int)Math.Floor((p.X - Left) / Pitch);
        var row = (int)Math.Floor((p.Y - Top) / RowHeight);
        if (col < 0 || col >= Columns || row < 0 || row >= 7) return;
        var day = Start.AddDays(col * 7 + row);
        SelectDay(day <= Map.Today ? day : Map.Today);
    }

    private void SelectDay(DateTime? date)
    {
        if (date == _selected) return;
        _selected = date;
        Detail = date is { } day && Map is not null
            ? string.Format(CultureInfo.CurrentCulture, AppResources.Heatmap_Day, day,
                StudyStatsService.ToMinutes(Map.SecondsOn(day))) : string.Empty;
        OnPropertyChanged(nameof(Detail));
    }

    public void Draw(ICanvas canvas, RectF dirtyRect)
    {
        if (Map is null || Pitch <= 0 || RowHeight <= 0) return;
        var culture = CultureInfo.CurrentCulture;
        var start = Start;
        var step = Pitch;
        var rowHeight = RowHeight;
        var gap = Math.Min(3, step * .2f);
        var w = step - gap;
        var h = rowHeight - gap;
        var radius = Math.Min(3, w / 3);
        Color[] colors = [Track, Blend(.28f), Blend(.52f), Blend(.76f), Brand];
        canvas.FontColor = Ink;
        canvas.FontSize = 12;
        var previousX = float.NegativeInfinity;
        foreach (var column in StudyHeatmap.MonthLabelColumns(start, Columns, (int)Math.Ceiling(MonthLabelSpacing / step)))
        {
            var x = Left + column * step;
            var month = start.AddDays(column * 7).ToString("MMM", culture);
            if (x + MonthLabelWidth <= Width)
                canvas.DrawString(month, x, 14, HorizontalAlignment.Left);
            // El mes recién empezado no cabe a la derecha de su columna: se alinea al borde si no pisa el anterior.
            else if (Width - previousX >= 2 * MonthLabelWidth - 8)
                canvas.DrawString(month, (float)Width, 14, HorizontalAlignment.Right);
            previousX = x;
        }
        for (int c = 0; c < Columns; c++)
        {
            var monday = start.AddDays(c * 7);
            float x = Left + c * step;
            for (int r = 0; r < 7; r++)
            {
                var day = monday.AddDays(r);
                if (day > Map.Today) break;
                float y = Top + r * rowHeight;
                if (c == 0 && r % 2 == 0)
                    canvas.DrawString(culture.DateTimeFormat.GetShortestDayName(day.DayOfWeek), 0, y + h / 2 + 4, HorizontalAlignment.Left);
                canvas.FillColor = colors[StudyHeatmap.Intensity(Map.SecondsOn(day))];
                canvas.FillRoundedRectangle(x, y, w, h, radius);
                if (day != Map.Today) continue;
                canvas.StrokeSize = 2;
                canvas.StrokeColor = Accent;
                canvas.DrawRoundedRectangle(x + 1, y + 1, w - 2, h - 2, radius);
            }
        }

        var yLegend = (float)Height - 14;
        var center = (float)Width / 2;
        canvas.DrawString(AppResources.Heatmap_Less, center - 44, yLegend + 10, HorizontalAlignment.Right);
        for (int i = 0; i < colors.Length; i++)
        {
            canvas.FillColor = colors[i];
            canvas.FillRoundedRectangle(center - 36 + i * 15, yLegend, 12, 12, 3);
        }
        canvas.DrawString(AppResources.Heatmap_More, center + 44, yLegend + 10, HorizontalAlignment.Left);
    }

    private Color Blend(float fraction) => new(
        Track.Red + (Brand.Red - Track.Red) * fraction,
        Track.Green + (Brand.Green - Track.Green) * fraction,
        Track.Blue + (Brand.Blue - Track.Blue) * fraction);
}
