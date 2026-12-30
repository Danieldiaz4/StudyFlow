using System.Collections.ObjectModel;
using StudyFlow.Helpers;

namespace StudyFlow.ViewModel;

/// <summary>Tipo de fila: un mismo logro puede estar en dos a la vez.</summary>
public enum AchievementRow { None, Featured, Nearest, Family, Custom }

/// <summary>
/// Fila de logros de Tú: los destacados, los más cercanos, una familia o los propios. El detalle del que se pulsa se abre debajo de su
/// propia fila, así que el orden de lectura y el del teclado son los de la página.
/// </summary>
public sealed class AchievementGroup : ObservableObject
{
    /// <param name="select">Abre o cierra el detalle; lo decide el ViewModel, porque solo hay uno abierto en la página.</param>
    public AchievementGroup(AchievementRow row, string name, IEnumerable<AchievementItem> items, Action<AchievementGroup, AchievementItem> select)
    {
        Row = row;
        Name = name;
        Items = new(items);
        SelectCommand = new(item => { if (item is not null) select(this, item); });
    }

    public AchievementRow Row { get; }
    public string Name { get; }
    public ObservableCollection<AchievementItem> Items { get; }
    public bool HasItems => Items.Count > 0;
    /// <summary>El logro con el detalle abierto en esta fila, o ninguno: la vista del detalle solo se crea si hace falta.</summary>
    public ObservableCollection<AchievementItem> Detail { get; } = [];
    public RelayCommand<AchievementItem> SelectCommand { get; }

    /// <summary>Sustituye los logros solo si cambian, para no volver a crear sus vistas en cada carga.</summary>
    internal void Replace(IReadOnlyList<AchievementItem> items)
    {
        if (Items.SequenceEqual(items)) return;
        Items.Clear();
        foreach (var item in items) Items.Add(item);
        OnPropertyChanged(nameof(HasItems));
    }
}
