using StudyFlow.Services;

namespace StudyFlow.Tests;

public sealed class StudyHeatmapTests
{
    [Fact]
    public void Intensity_UsesActualStudyTime()
    {
        int[] seconds = [0, 1, 899, 900, 1799, 1800, 3599, 3600];
        Assert.Equal(new[] { 0, 1, 1, 2, 2, 3, 3, 4 }, seconds.Select(StudyHeatmap.Intensity));
    }

    [Fact]
    public void Sunday_IncludesFirstMondayAndOmitsFutureDays()
    {
        var today = new DateTime(2026, 12, 13);
        var first = today.AddDays(-370);
        var map = new StudyHeatmap(today, new Dictionary<DateTime, (int, int)>
        {
            [first.AddDays(-1)] = (90, 1), [first] = (120, 1),
            [today.AddDays(-1)] = (1, 1), [today] = (5, 1), [today.AddDays(1)] = (90, 1)
        });
        Assert.Equal(first, map.FirstMonday);
        Assert.Equal(3, map.ActiveDays);
        Assert.Equal(2, map.BestStreak);
        Assert.Equal(120, map.SecondsOn(first));
    }

    [Theory]
    // Empieza a mitad de junio y julio cae en la columna 3: junio cede el sitio.
    [InlineData("2026-06-15", 4, new[] { 3, 7, 12, 16, 20, 25 })]
    // Febrero se ve entero: conserva su nombre aunque marzo no quepa a 5 columnas.
    [InlineData("2026-02-02", 5, new[] { 0, 9, 17, 22 })]
    public void MonthLabelColumns_CloseMonths_OnlyAPartialFirstMonthGivesWay(string firstMonday, int minColumns, int[] expected)
    {
        var start = DateTime.Parse(firstMonday, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(expected, StudyHeatmap.MonthLabelColumns(start, columns: 26, minColumns));
    }
}
