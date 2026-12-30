using StudyFlow.Data;
using StudyFlow.Models;

namespace StudyFlow.Services;

/// <summary>Cálculo puro sobre proyecciones: fechas locales del inicio, segundos reales y metas demostrables.</summary>
public sealed class AchievementEvaluator
{
    public IReadOnlyList<AchievementProgress> Evaluate(AchievementSnapshot snapshot, DateTime utcNow, TimeZoneInfo zone)
    {
        var sessions = snapshot.Sessions.Where(s => s.DurationSeconds > 0 && s.StartedAtUtc <= utcNow)
            .Select(s => (Session: s, Date: TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(s.StartedAtUtc, DateTimeKind.Utc), zone).Date)).ToArray();
        var dates = sessions.Select(s => s.Date).Distinct().Order().ToArray();
        long seconds = sessions.Sum(s => (long)s.Session.DurationSeconds);
        var streak = 0;
        var longest = 0;
        var returned = false;
        for (var i = 0; i < dates.Length; i++)
        {
            var gap = i == 0 ? 0 : (dates[i] - dates[i - 1]).Days;
            streak = gap == 1 ? streak + 1 : 1;
            longest = Math.Max(longest, streak);
            returned |= gap >= 8;
        }
        var weekDays = dates.GroupBy(DBManager.WeekStartOf).Select(g => g.Count()).DefaultIfEmpty().Max();
        var histories = snapshot.Goals.GroupBy(g => g.GoalId).ToDictionary(g => g.Key, g => g.OrderBy(h => h.WeekStart, StringComparer.Ordinal).ToArray());
        var topics = snapshot.TopicIds.ToHashSet(StringComparer.Ordinal);
        // La mejor semana (para la primera meta) y las semanas distintas con alguna meta vigente cumplida.
        double goalRatio = 0;
        var goalWeeks = 0;
        foreach (var week in sessions.GroupBy(s => DBManager.WeekStartOf(s.Date)))
        {
            var key = WeeklyGoalHistory.WeekKey(week.Key);
            var byTopic = week.Where(s => s.Session.TopicId is not null).GroupBy(s => s.Session.TopicId!)
                .ToDictionary(g => g.Key, g => g.Sum(s => (long)s.Session.DurationSeconds));
            var total = week.Sum(s => (long)s.Session.DurationSeconds);
            var met = false;
            foreach (var history in histories)
            {
                if (history.Key != WeeklyGoal.GlobalId && !topics.Contains(history.Key)) continue;
                var goal = history.Value.LastOrDefault(h => string.CompareOrdinal(h.WeekStart, key) <= 0);
                if (goal is null || goal.Minutes <= 0) continue;
                var actual = history.Key == WeeklyGoal.GlobalId ? total : byTopic.GetValueOrDefault(history.Key);
                goalRatio = Math.Max(goalRatio, Math.Min(1, actual / (goal.Minutes * 60d)));
                met |= actual >= goal.Minutes * 60L;
            }
            if (met) goalWeeks++;
        }
        return AchievementCatalog.All.Select(d => new AchievementProgress(d, d.Condition switch
        {
            AchievementCondition.Sessions => sessions.LongLength,
            AchievementCondition.Days => dates.LongLength,
            AchievementCondition.WeekDays => weekDays,
            AchievementCondition.Streak => longest,
            AchievementCondition.WeeklyGoal => goalRatio,
            AchievementCondition.GoalWeeks => goalWeeks,
            AchievementCondition.Return => returned ? 1 : 0,
            AchievementCondition.Seconds => seconds,
            _ => 0
        })).ToArray();
    }
}
