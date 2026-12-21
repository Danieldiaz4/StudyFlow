using StudyFlow.Services;

namespace StudyFlow.Tests.Fakes;

/// <summary>Sustituye a la navegación cuando falla: registra las rutas pedidas y responde con <paramref name="error"/>.</summary>
public sealed class FailingNavigationService(Exception error) : INavigationService
{
    public List<string> Attempts { get; } = [];

    public Task GoToAsync(string route, IDictionary<string, object>? parameters = null)
    {
        Attempts.Add(route);
        return Task.FromException(error);
    }
}
