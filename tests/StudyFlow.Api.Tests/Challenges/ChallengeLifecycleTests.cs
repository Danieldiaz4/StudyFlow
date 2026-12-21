using System.Net;

namespace StudyFlow.Api.Tests;

/// <summary>Creación, límites, visibilidad, arranque y salidas del organizador en los retos.</summary>
public sealed class ChallengeLifecycleTests : ChallengesTestBase
{
    // ---------- Creación ----------

    [Fact]
    public async Task CreateChallenge_ValidRequest_Returns201WithLocalPeriod()
    {
        var ana = await RegisterAsync(displayName: "Ana");
        var beto = await RegisterAsync(displayName: "Beto");
        await BecomeFriendsWithAsync(ana, beto);
        var start = DefaultStartDate;

        var challenge = await ReadSuccessAsync<ChallengeDto>(
            await CreateRawAsync(ana, [beto], startDate: start), HttpStatusCode.Created);

        Assert.Equal("pending", challenge.Status);
        Assert.Equal(start, challenge.StartDate);
        Assert.Equal(Zone, challenge.TimeZoneId);
        Assert.Equal("active", challenge.MyState);
        Assert.Equal(60, challenge.MyGoalMinutes);
        Assert.True(challenge.IsOrganizer);

        // 00:00 locales de la fecha de inicio en Madrid; el fin son las 00:00 locales 7 días después y el cierre, +48 h.
        var madrid = TimeZoneInfo.FindSystemTimeZoneById(Zone);
        var localStart = TimeZoneInfo.ConvertTimeFromUtc(challenge.StartUtc.UtcDateTime, madrid);
        var localEnd = TimeZoneInfo.ConvertTimeFromUtc(challenge.EndUtc.UtcDateTime, madrid);
        Assert.Equal(start.ToDateTime(TimeOnly.MinValue), localStart);
        Assert.Equal(start.AddDays(7).ToDateTime(TimeOnly.MinValue), localEnd);
        Assert.Equal(TimeSpan.FromHours(48), challenge.SubmissionClosesUtc - challenge.EndUtc);

        // El organizador ve al invitado pendiente.
        Assert.Contains(challenge.Participants, p => p.IsOrganizer && p.State == "active");
        Assert.Contains(challenge.Participants, p => p.AccountId == beto.AccountId && p.State == "invited");
    }

    // ---------- Límites ----------

    [Fact]
    public async Task CreateChallenge_FourthOpenChallenge_Returns409ChallengeLimit()
    {
        var ana = await RegisterAsync();
        for (var i = 0; i < 3; i++)
        {
            await CreateAsync(ana);
        }

        await AssertProblemAsync(await CreateRawAsync(ana, []), HttpStatusCode.Conflict, "challenge_limit");
    }

    [Fact]
    public async Task InviteToChallenge_BeyondSixParticipants_Returns409ParticipantLimitUntilASlotIsFreed()
    {
        var ana = await RegisterAsync(displayName: "Ana");
        var invitees = new AuthResponseDto[6];
        for (var i = 0; i < invitees.Length; i++)
        {
            invitees[i] = await RegisterAsync(displayName: $"Persona {i + 1}");
        }

        await BecomeFriendsWithAsync(ana, invitees);
        var challenge = await CreateAsync(ana, invitees[..5]);
        var extra = invitees[5];

        // Organizador + 5 invitaciones pendientes = 6: no cabe nadie más.
        await AssertProblemAsync(await InviteRawAsync(ana, challenge.Id, extra), HttpStatusCode.Conflict, "participant_limit");

        // Un rechazo libera la plaza; reinvitar después a quien rechazó vuelve a superar el máximo.
        await DeclineRawAsync(invitees[0], challenge.Id);
        await ReadSuccessAsync<ChallengeDto>(await InviteRawAsync(ana, challenge.Id, extra), HttpStatusCode.OK);
        await AssertProblemAsync(
            await InviteRawAsync(ana, challenge.Id, invitees[0]), HttpStatusCode.Conflict, "participant_limit");
    }

    // ---------- Privacidad ----------

    [Fact]
    public async Task GetChallenge_ByStranger_Returns404NotFound()
    {
        var ana = await RegisterAsync();
        var stranger = await RegisterAsync();
        var challenge = await CreateAsync(ana);

        await AssertProblemAsync(await GetRawAsync(stranger, challenge.Id), HttpStatusCode.NotFound, "not_found");
    }

    // ---------- Inicio y salidas ----------

    [Fact]
    public async Task Start_WithFewerThanTwoActiveParticipants_IsCancelledNotEnoughParticipants()
    {
        var ana = await RegisterAsync();
        var beto = await RegisterAsync();
        await BecomeFriendsWithAsync(ana, beto);
        var challenge = await CreateAsync(ana, beto);

        // Beto nunca acepta: al llegar el inicio solo queda el organizador.
        MoveClockTo(challenge.StartUtc.UtcDateTime.AddMinutes(1));
        ana = await Renew(ana);
        var after = await GetAsync(ana, challenge.Id);

        Assert.Equal("cancelled", after.Status);
        Assert.Equal("not_enough_participants", after.CancelReason);
        Assert.Equal(1, after.ActiveCount);
    }

    [Fact]
    public async Task LeaveChallenge_OrganizerBeforeStart_CancelsForEveryoneAndOrganizerStillSeesIt()
    {
        var ana = await RegisterAsync();
        var beto = await RegisterAsync();
        var challenge = await PairChallengeAsync(ana, beto);

        var left = await LeaveAsync(ana, challenge.Id);

        Assert.Equal("cancelled", left.Status);
        Assert.Equal("organizer_left", left.CancelReason);
        var betoView = await GetAsync(beto, challenge.Id);
        Assert.Equal("cancelled", betoView.Status);
        Assert.Equal("organizer_left", betoView.CancelReason);
        // El organizador sigue viendo el reto que canceló, con su fila en «left».
        var organizerView = await GetAsync(ana, challenge.Id);
        Assert.Equal("left", organizerView.Participants.Single(p => p.IsOrganizer).State);
    }

    [Fact]
    public async Task LeaveChallenge_OrganizerThenLastParticipantAfterStart_ContinuesThenCancelsNoActiveParticipants()
    {
        var ana = await RegisterAsync();
        var beto = await RegisterAsync();
        var challenge = await PairChallengeAsync(ana, beto);
        MoveClockTo(challenge.StartUtc.UtcDateTime.AddMinutes(1));
        ana = await Renew(ana);
        beto = await Renew(beto);

        // El organizador sale tras el inicio: sin poderes especiales, el reto sigue.
        var left = await LeaveAsync(ana, challenge.Id);

        Assert.Equal("active", left.Status);
        Assert.Equal("left", left.MyState);
        Assert.Null(left.CancelReason);
        Assert.Equal(1, (await GetAsync(beto, challenge.Id)).ActiveCount);

        // Sale el último activo: el reto se cancela.
        var last = await LeaveAsync(beto, challenge.Id);

        Assert.Equal("cancelled", last.Status);
        Assert.Equal("no_active_participants", last.CancelReason);
        Assert.Equal("cancelled", (await GetAsync(ana, challenge.Id)).Status);
    }
}
