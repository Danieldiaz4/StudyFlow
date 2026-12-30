using System.Globalization;
using SQLite;

namespace StudyFlow.Models;

/// <summary>De qué es la cifra de un logro propio. El número se guarda en SQLite: no se cambia ni se reutiliza.</summary>
public enum CustomAchievementFamily { Hours = 1, Sessions = 2, Days = 3, Streak = 4 }

/// <summary>Resultado de crear o editar un logro propio. <c>DBManager</c> lo decide dentro de la transacción.</summary>
public enum CustomAchievementSaveResult { Saved, LimitReached, AlreadyUnlocked, NotFound }

/// <summary>
/// Logro creado por la persona. Cuenta las sesiones empezadas desde <see cref="CreatedAtUtc"/>, que no cambia al editarlo.
/// Nunca se comparte ni se destaca: vive en su tabla, fuera de <see cref="AchievementCatalog"/> y de <see cref="AchievementUnlock"/>.
/// </summary>
public sealed class CustomAchievement
{
    public const int MaxNameLength = 40;
    /// <summary>Pendientes a la vez. Los conseguidos no cuentan.</summary>
    public const int MaxPending = 10;

    private DateTime _createdAtUtc;
    private DateTime? _unlockedAtUtc;

    [PrimaryKey]
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string Name { get; set; } = string.Empty;
    public CustomAchievementFamily Family { get; set; } = CustomAchievementFamily.Hours;
    /// <summary>En la unidad de la familia: horas, sesiones o días.</summary>
    public int Target { get; set; }
    /// <summary>Tema al que se limita, o nulo si vale cualquiera. Puede que el tema ya no exista.</summary>
    public string? TopicId { get; set; }
    /// <summary>Dibujo elegido, uno de <see cref="Icons"/>, o <see cref="AchievementSymbol.Unknown"/> para usar el de la familia.</summary>
    public AchievementSymbol Icon { get; set; }
    public DateTime CreatedAtUtc
    {
        get => _createdAtUtc;
        set => _createdAtUtc = DateTime.SpecifyKind(value, DateTimeKind.Utc);
    }
    /// <summary>Nulo mientras está pendiente. Una vez conseguido no se pierde aunque se borren sesiones.</summary>
    public DateTime? UnlockedAtUtc
    {
        get => _unlockedAtUtc;
        set => _unlockedAtUtc = value is { } date ? DateTime.SpecifyKind(date, DateTimeKind.Utc) : null;
    }
    public bool CelebrationConsumed { get; set; }

    [Ignore]
    public bool IsUnlocked => UnlockedAtUtc is not null;

    /// <summary>Dibujos que se pueden elegir, en el orden del formulario. Los cuatro primeros son los de las familias.</summary>
    public static IReadOnlyList<AchievementSymbol> Icons { get; } = Array.AsReadOnly(new[]
    {
        AchievementSymbol.Hours, AchievementSymbol.Sessions, AchievementSymbol.Days, AchievementSymbol.Streak,
        AchievementSymbol.Goal, AchievementSymbol.Pencil, AchievementSymbol.Graduation, AchievementSymbol.Flask,
        AchievementSymbol.Code, AchievementSymbol.Speech, AchievementSymbol.Chart, AchievementSymbol.Music
    });

    /// <summary>El dibujo que se enseña: el elegido o, si no lo hay o no se conoce, el de la familia.</summary>
    [Ignore]
    public AchievementSymbol Symbol => Icons.Contains(Icon) ? Icon : AchievementDefinition.SymbolOf(Condition);

    /// <summary>Equivalente del catálogo: así comparte cálculo y textos de progreso con los oficiales.</summary>
    [Ignore]
    public AchievementCondition Condition => Family switch
    {
        CustomAchievementFamily.Hours => AchievementCondition.Seconds,
        CustomAchievementFamily.Sessions => AchievementCondition.Sessions,
        CustomAchievementFamily.Days => AchievementCondition.Days,
        _ => AchievementCondition.Streak
    };

    /// <summary><see cref="Target"/> en la unidad de <see cref="Condition"/>: las horas, en segundos.</summary>
    [Ignore]
    public long ConditionTarget => Family == CustomAchievementFamily.Hours ? Target * 3600L : Target;

    /// <summary>Cifra máxima de cada familia, o 0 si no existe. La mínima es 1.</summary>
    public static int MaxTarget(CustomAchievementFamily family) => family switch
    {
        CustomAchievementFamily.Hours => 5000,
        CustomAchievementFamily.Sessions => 5000,
        CustomAchievementFamily.Days => 3650,
        CustomAchievementFamily.Streak => 1000,
        _ => 0
    };

    public static bool IsValidTarget(CustomAchievementFamily family, int target) => target >= 1 && target <= MaxTarget(family);

    /// <summary>Sin espacios al principio, al final ni repetidos.</summary>
    public static string NormalizeName(string? name) =>
        string.Join(' ', (name ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>La longitud se cuenta en caracteres visibles, como en el alias.</summary>
    public static bool IsNameTooLong(string normalizedName) =>
        StringInfo.ParseCombiningCharacters(normalizedName).Length > MaxNameLength;

    /// <summary>Nombre ya normalizado, familia conocida y cifra dentro de su rango.</summary>
    public bool IsValid() => Name.Length > 0 && !IsNameTooLong(Name) && IsValidTarget(Family, Target);
}

/// <summary>Logro propio con el nombre actual de su tema y lo que lleva, en la unidad de <see cref="CustomAchievement.Condition"/>.</summary>
/// <param name="TopicName">Nulo si no tiene tema o si ya no existe.</param>
public sealed record CustomAchievementProgress(CustomAchievement Achievement, string? TopicName, double Current = 0);

/// <summary>Logro propio recién conseguido, para el aviso. Lleva su nombre: puede borrarse antes de mostrarlo.</summary>
public sealed record CustomCelebration(string Id, string Name, AchievementSymbol Symbol);

/// <summary>Símbolo de un logro en el aviso, del catálogo o propio.</summary>
public sealed record CelebrationBadge(AchievementSymbol Symbol, int Level, bool IsCustom);
