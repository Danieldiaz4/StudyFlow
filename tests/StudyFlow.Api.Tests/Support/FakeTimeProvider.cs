namespace StudyFlow.Api.Tests;

/// <summary>
/// Reloj controlable: <see cref="Advance"/> mueve la hora que usan los JWT, las caducidades de
/// refresco y las comprobaciones de la API. Escrito a mano para no depender de librerías de mocking.
/// </summary>
public sealed class FakeTimeProvider : TimeProvider
{
    private readonly object _gate = new();
    private DateTimeOffset _utcNow;

    public FakeTimeProvider(DateTimeOffset utcNow) => _utcNow = utcNow;

    public override DateTimeOffset GetUtcNow()
    {
        lock (_gate)
        {
            return _utcNow;
        }
    }

    public void Advance(TimeSpan delta)
    {
        lock (_gate)
        {
            _utcNow = _utcNow.Add(delta);
        }
    }
}
