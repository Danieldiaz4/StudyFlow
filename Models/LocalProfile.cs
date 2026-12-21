using System.Globalization;
using SQLite;
using StudyFlow.Resources.Strings;

namespace StudyFlow.Models;

public sealed class LocalProfile
{
    [PrimaryKey]
    public int Id { get; set; } = 1;
    public string Alias { get; set; } = string.Empty;

    public static string NormalizeAlias(string? alias, bool truncate = false)
    {
        var value = (alias ?? string.Empty).Trim();
        var elements = StringInfo.ParseCombiningCharacters(value);
        if (elements.Length <= 30) return value;
        if (truncate) return value[..elements[30]];
        throw new ArgumentException(AppResources.LocalProfile_AliasTooLong, nameof(alias));
    }
}
