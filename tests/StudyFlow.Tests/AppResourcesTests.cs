using System.Collections;
using System.Globalization;
using System.Resources;
using System.Text.RegularExpressions;
using StudyFlow.Resources.Strings;

namespace StudyFlow.Tests;

/// <summary>
/// Los textos de la UI viven en AppResources.resx (español, neutro) y AppResources.en.resx. Un texto sin traducir o con
/// marcadores {n} distintos rompería string.Format solo en un idioma, sin que ningún otro test lo viera.
/// </summary>
public sealed partial class AppResourcesTests
{
    [Fact]
    public void EnglishResources_EveryNeutralKey_HasTranslationWithSamePlaceholders()
    {
        var manager = AppResources.ResourceManager;
        var neutral = Read(manager.GetResourceSet(CultureInfo.InvariantCulture, createIfNotExists: true, tryParents: false));
        var english = Read(manager.GetResourceSet(CultureInfo.GetCultureInfo("en"), createIfNotExists: true, tryParents: false));

        Assert.NotEmpty(neutral);
        var problems = neutral
            .Where(pair => !english.TryGetValue(pair.Key, out var en) || string.IsNullOrWhiteSpace(en)
                           || Placeholders(pair.Value) != Placeholders(en))
            .Select(pair => pair.Key)
            .ToList();
        Assert.Empty(problems);
    }

    private static Dictionary<string, string> Read(ResourceSet? set) =>
        set is null
            ? []
            : set.Cast<DictionaryEntry>().ToDictionary(e => (string)e.Key, e => e.Value as string ?? string.Empty);

    private static string Placeholders(string text) =>
        string.Join(',', PlaceholderRegex().Matches(text).Select(m => m.Groups[1].Value).Distinct().Order());

    [GeneratedRegex(@"\{(\d+)")]
    private static partial Regex PlaceholderRegex();
}
