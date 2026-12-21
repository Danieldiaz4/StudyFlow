using System.Net;

namespace StudyFlow.Api.Tests;

/// <summary>Envío de sesiones: idempotencia entre dispositivos, sustitución, ventana de envío y límite de sesiones.</summary>
public sealed class ChallengeContributionTests : ChallengesTestBase
{
    /// <summary>Reto con dos participantes activos ya iniciado (reloj 3 h después del inicio).</summary>
    private async Task<(ChallengeDto Challenge, AuthResponseDto Ana, AuthResponseDto Beto)> StartedPairAsync(int goalMinutes = 30)
    {
        var ana = await RegisterAsync(displayName: "Ana");
        var beto = await RegisterAsync(displayName: "Beto");
        var challenge = await PairChallengeAsync(ana, beto, goalMinutes);
        MoveClockTo(challenge.StartUtc.UtcDateTime.AddHours(3));
        return (challenge, await Renew(ana), await Renew(beto));
    }

    [Fact]
    public async Task Submit_SameSessionFromAnotherDevice_CountsOnceAndEachDeviceReplacesItsOwnSet()
    {
        var (challenge, ana, _) = await StartedPairAsync();
        var start = challenge.StartUtc.UtcDateTime;
        var first = Session(start.AddHours(1), 30);
        var second = Session(start.AddHours(2), 30);
        var firstDevice = Guid.NewGuid();
        var secondDevice = Guid.NewGuid();

        Assert.Equal(3600, await SubmitAsync(ana, challenge.Id, firstDevice, first, second));
        // Reenviar el mismo conjunto no cambia nada.
        Assert.Equal(3600, await SubmitAsync(ana, challenge.Id, firstDevice, first, second));
        // La misma sesión desde otro dispositivo (copia restaurada) se ignora.
        Assert.Equal(3600, await SubmitAsync(ana, challenge.Id, secondDevice, first));
        Assert.Equal(1, await CountContributionsOfSessionAsync(challenge.Id, first.SessionId));

        // Un envío sustituye todo el conjunto de ese dispositivo: la segunda sesión deja de contar.
        Assert.Equal(1800, await SubmitAsync(ana, challenge.Id, firstDevice, first));
        Assert.Equal(0, await CountContributionsOfSessionAsync(challenge.Id, second.SessionId));
    }

    [Fact]
    public async Task Submit_LateInGrading_IsAcceptedAndProvisionalUntilTheWindowCloses()
    {
        var (challenge, ana, _) = await StartedPairAsync();
        var end = challenge.EndUtc.UtcDateTime;
        MoveClockTo(end.AddMinutes(1));
        ana = await Renew(ana);

        // Sesión que empezó 10 min antes del fin: cuentan esos 10 min, aunque se envíe ya en grading.
        var counted = await SubmitAsync(ana, challenge.Id, Guid.NewGuid(), Session(end.AddMinutes(-10), 60));
        var view = await GetAsync(ana, challenge.Id);

        Assert.Equal(600, counted);
        Assert.Equal("grading", view.Status);
        Assert.True(view.IsProvisional);

        MoveClockTo(challenge.SubmissionClosesUtc.UtcDateTime.AddMinutes(1));
        ana = await Renew(ana);
        var closed = await SubmitRawAsync(ana, challenge.Id, Guid.NewGuid(), Session(end.AddMinutes(-20), 10));

        await AssertProblemAsync(closed, HttpStatusCode.Conflict, "submission_closed");
    }

    [Fact]
    public async Task Submit_MoreThanFiveHundredSessions_Returns400ValidationFailed()
    {
        var (challenge, ana, _) = await StartedPairAsync();
        var inside = challenge.StartUtc.UtcDateTime.AddHours(1);
        var sessions = Enumerable.Range(0, 501).Select(i => Session(inside.AddSeconds(i), 1)).ToArray();

        var response = await SubmitRawAsync(ana, challenge.Id, Guid.NewGuid(), sessions);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "validation_failed");
    }
}
