using System.Net;

namespace StudyFlow.Api.Tests;

/// <summary>Consolidación del resultado, bajas, distintivo y borrado de cuentas en retos.</summary>
public sealed class ChallengeResultTests : ChallengesTestBase
{
    /// <summary>Lleva el reloj más allá de la ventana de envío y renueva el token de la cuenta.</summary>
    private async Task<AuthResponseDto> PastSubmissionWindowAsync(ChallengeDto challenge, AuthResponseDto account)
    {
        MoveClockTo(challenge.SubmissionClosesUtc.UtcDateTime.AddMinutes(1));
        return await Renew(account);
    }

    [Fact]
    public async Task Result_LeaverAfterStartIsExcluded_ChallengeSucceedsWithBadge()
    {
        var ana = await RegisterAsync(displayName: "Ana");
        var beto = await RegisterAsync(displayName: "Beto");
        var carla = await RegisterAsync(displayName: "Carla");
        await BecomeFriendsWithAsync(ana, beto, carla);
        var challenge = await ReadSuccessAsync<ChallengeDto>(
            await CreateRawAsync(ana, [beto, carla], goalMinutes: 30), HttpStatusCode.Created);
        await AcceptAsync(beto, challenge.Id, 30);
        await AcceptAsync(carla, challenge.Id, 30);
        MoveClockTo(challenge.StartUtc.UtcDateTime.AddMinutes(1));
        ana = await Renew(ana);
        beto = await Renew(beto);
        carla = await Renew(carla);
        var inside = challenge.StartUtc.UtcDateTime.AddMinutes(1);
        await SubmitAsync(ana, challenge.Id, Guid.NewGuid(), Session(inside, 30));
        await SubmitAsync(beto, challenge.Id, Guid.NewGuid(), Session(inside, 30));

        // Carla se va tras el inicio sin cumplir: queda fuera del resultado.
        await LeaveAsync(carla, challenge.Id);
        ana = await PastSubmissionWindowAsync(challenge, ana);
        var result = await GetAsync(ana, challenge.Id);

        Assert.Equal("succeeded", result.Status);
        Assert.True(result.EarnedBadge);
        Assert.Equal(2, result.ActiveCount);
        Assert.Equal(2, result.MetCount);
    }

    [Fact]
    public async Task DeleteAccount_AfterConsolidation_ResultStaysStableAndRowIsAnonymousWithSnapshotName()
    {
        var ana = await RegisterAsync(displayName: "Ana");
        var beto = await RegisterAsync(displayName: "Beto");
        var challenge = await PairChallengeAsync(ana, beto, goalMinutes: 30);
        MoveClockTo(challenge.StartUtc.UtcDateTime.AddMinutes(1));
        ana = await Renew(ana);
        beto = await Renew(beto);
        var inside = challenge.StartUtc.UtcDateTime.AddMinutes(1);
        await SubmitAsync(ana, challenge.Id, Guid.NewGuid(), Session(inside, 30));
        await SubmitAsync(beto, challenge.Id, Guid.NewGuid(), Session(inside, 30));
        ana = await PastSubmissionWindowAsync(challenge, ana);
        Assert.Equal("succeeded", (await GetAsync(ana, challenge.Id)).Status);

        beto = await Renew(beto);
        Assert.Equal(HttpStatusCode.NoContent, (await DeleteAccountAsync(beto.AccessToken, Password)).StatusCode);

        var after = await GetAsync(ana, challenge.Id);
        Assert.Equal("succeeded", after.Status);
        Assert.True(after.EarnedBadge);
        Assert.Equal(2, after.MetCount);
        Assert.Equal(1800, after.MySeconds);
        var anonymized = Assert.Single(after.Participants, p => p.AccountId is null);
        Assert.Equal("Beto", anonymized.DisplayName);
        Assert.Equal("active", anonymized.State);
        Assert.Equal(1800, anonymized.CountedSeconds);
    }
}
