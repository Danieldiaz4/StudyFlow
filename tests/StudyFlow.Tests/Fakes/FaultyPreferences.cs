using Microsoft.Maui.Storage;

namespace StudyFlow.Tests.Fakes;

/// <summary>Preferencias en memoria con fallos inyectables: <see cref="RemoveError"/> hace que <see cref="Remove"/> lance.</summary>
public sealed class FaultyPreferences : IPreferences
{
    private readonly Dictionary<string, object?> _values = [];

    public Exception? RemoveError { get; set; }

    public bool ContainsKey(string key, string? sharedName = null) => _values.ContainsKey(key);

    public void Remove(string key, string? sharedName = null)
    {
        if (RemoveError is not null) throw RemoveError;
        _values.Remove(key);
    }

    public void Clear(string? sharedName = null) => _values.Clear();

    public void Set<T>(string key, T value, string? sharedName = null) => _values[key] = value;

    public T Get<T>(string key, T defaultValue, string? sharedName = null) =>
        _values.TryGetValue(key, out var value) && value is T typed ? typed : defaultValue;
}
