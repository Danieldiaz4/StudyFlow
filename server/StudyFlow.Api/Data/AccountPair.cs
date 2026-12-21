namespace StudyFlow.Api.Data;

/// <summary>
/// Pareja de cuentas en forma canónica (<see cref="LowId"/> &lt; <see cref="HighId"/> según
/// <see cref="Guid.CompareTo(Guid)"/>). El orden solo se calcula en código: SQL Server ordena
/// <c>uniqueidentifier</c> de otra forma, así que no hay restricción CHECK en la base; basta con que
/// todas las escrituras usen este tipo para que los índices únicos detecten duplicados.
/// </summary>
public readonly record struct AccountPair
{
    public AccountPair(Guid first, Guid second)
    {
        if (first == second)
        {
            throw new ArgumentException("Una pareja necesita dos cuentas distintas.", nameof(second));
        }

        (LowId, HighId) = first.CompareTo(second) < 0 ? (first, second) : (second, first);
    }

    public Guid LowId { get; }

    public Guid HighId { get; }
}
