using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Data;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;

namespace StudyFlow.Tests;

/// <summary>Reglas de códigos de invitación (<see cref="FriendRules"/>) y su validación previa en <see cref="FriendsService"/>.</summary>
public sealed class FriendsRulesTests
{
    [Theory]
    [InlineData("abcd-efgh ", "ABCDEFGH")]
    [InlineData("  ab-cd\tef gh\n", "ABCDEFGH")]
    [InlineData(null, "")]
    public void NormalizeInvitationCode_RemovesSpacesAndDashesAndUppercases(string? input, string expected)
    {
        Assert.Equal(expected, FriendRules.NormalizeInvitationCode(input));
    }

    [Theory]
    [InlineData("ABCDEFG")]
    [InlineData("ABCDEFGHI")]
    [InlineData("ABCDEFG!")]
    [InlineData("ABCDÉFGH")]
    public void ValidateInvitationCode_InvalidNormalizedCode_ReturnsMessage(string code)
    {
        Assert.NotNull(FriendRules.ValidateInvitationCode(code));
    }

    // Alfabeto sin 0, 1, O, I ni L para que el código no se confunda al dictarlo.
    [Theory]
    [InlineData("ABCDEFG0")]
    [InlineData("ABCDEFGO")]
    [InlineData("ABCDEFGL")]
    public void ValidateInvitationCode_AmbiguousCharacter_ReturnsAmbiguousMessage(string code)
    {
        Assert.Equal(FriendRules.InvitationCodeAmbiguousMessage, FriendRules.ValidateInvitationCode(code));
    }

    [Theory]
    [InlineData("ABCDEFGH")]
    [InlineData("A2B3C4D5")]
    public void ValidateInvitationCode_EightLettersOrDigits_ReturnsNull(string code)
    {
        Assert.Null(FriendRules.ValidateInvitationCode(code));
    }

    [Fact]
    public void FormatInvitationCode_EightCharactersAreSplitInTwoBlocks()
    {
        Assert.Equal("ABCD-EFGH", FriendRules.FormatInvitationCode("ABCDEFGH"));
    }
}

/// <summary>Validación local del código antes de llamar al servidor, y ciclo de vida de <see cref="FriendsService"/>.</summary>
public sealed class FriendsServiceCodeValidationTests : IDisposable
{
    private static readonly Uri Server = new("https://api.studyflow.test/");
    private readonly FakeTimeProvider _time = new(FriendsTestData.Now);
    private readonly FakeConnectivity _connectivity = new();
    private readonly FakeApiHandler _handler = new();
    private readonly FakeAuthenticatedApiCaller _caller = new(FakeApiHandler.AnaId);
    private readonly FriendsService _service;

    public FriendsServiceCodeValidationTests()
    {
        var api = new Conexion(new HttpClient(_handler), _connectivity, NullLogger<Conexion>.Instance, Server);
        _service = new FriendsService(api, _caller, _time, NullLogger<FriendsService>.Instance);
    }

    public void Dispose() => _service.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("abcd-efgh ")]
    [InlineData("AB CD EF GH")]
    public async Task SendFriendRequestAsync_FormattedCode_SendsNormalizedCode(string input)
    {
        _handler.Route("friend-requests").Reply(HttpStatusCode.Created,
            FriendsTestData.Request(FriendsTestData.NewRequest, FakeApiHandler.CarlaId, "Carla", FriendsTestData.Now));

        var result = await _service.SendFriendRequestAsync(input, Ct);

        Assert.True(result.IsSuccess);
        Assert.Equal("{\"code\":\"ABCDEFGH\"}", Assert.Single(_handler.CallsTo("friend-requests")).Body);
    }

    [Theory]
    [InlineData("   ")]
    [InlineData("ABCDEFG")]
    [InlineData("ABCD#EFG")]
    public async Task SendFriendRequestAsync_InvalidCode_ReturnsValidationFailedWithoutRequest(string input)
    {
        var result = await _service.SendFriendRequestAsync(input, Ct);

        Assert.Equal(FriendsResultStatus.ValidationFailed, result.Status);
        Assert.Single(result.FieldErrors[FriendFields.Code]);
        Assert.Empty(_handler.Calls);
        Assert.Equal(0, _caller.CallCount);
    }
}
