using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Data;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;

namespace StudyFlow.Tests;

/// <summary>«Compartir automáticamente» en la privacidad de <see cref="FriendsService"/>: contrato del PUT y avisos.</summary>
public sealed class FriendsServiceAutoShareTests : IDisposable
{
    private const string Privacy = "me/privacy";
    private static readonly Uri Server = new("https://api.studyflow.test/");
    private static readonly Guid Ana = FakeApiHandler.AnaId;
    private readonly FakeTimeProvider _time = new(FriendsTestData.Now);
    private readonly FakeConnectivity _connectivity = new();
    private readonly FakeApiHandler _handler = new();
    private readonly FakeAuthenticatedApiCaller _caller = new(Ana);
    private readonly FriendsService _service;

    public FriendsServiceAutoShareTests()
    {
        var api = new Conexion(new HttpClient(_handler), _connectivity, NullLogger<Conexion>.Instance, Server);
        _service = new FriendsService(api, _caller, _time, NullLogger<FriendsService>.Instance);
    }

    public void Dispose() => _service.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static JsonElement Body(FakeApiHandler.ApiCall call) => JsonDocument.Parse(call.Body).RootElement;

    private IReadOnlyList<FakeApiHandler.ApiCall> Puts() => _handler.CallsTo(Privacy).Where(c => c.Method == HttpMethod.Put).ToArray();

    [Fact]
    public async Task SetAutoShareAsync_AcceptsValue_SendsServerValueUnchangedAndOnlyTheChangedSetting()
    {
        _handler.Route(Privacy).Reply(HttpStatusCode.OK, SharingTestData.Privacy(false, false, false));
        await _service.GetPrivacyAsync(Ct);
        // SetAutoShareAsync relee siempre la privacidad antes del PUT.
        _handler.Route(Privacy).Reply(HttpStatusCode.OK, SharingTestData.Privacy(false, false, false))
            .Reply(HttpStatusCode.OK, SharingTestData.Privacy(false, true, false));

        var result = await _service.SetAutoShareAsync(true, null, Ct);

        Assert.True(result.IsSuccess);
        Assert.True(result.Value!.AutoShareAchievements);
        var json = Body(Assert.Single(Puts()));
        Assert.False(json.GetProperty("acceptsFriendRequests").GetBoolean());
        Assert.True(json.GetProperty("autoShareAchievements").GetBoolean());
        Assert.False(json.TryGetProperty("autoShareWeeklyGoals", out _));
    }

    [Fact]
    public async Task SetAutoShareAsync_UnknownAccepts_ReadsServerFirstThenUpdates()
    {
        _handler.Route(Privacy).Reply(HttpStatusCode.OK, SharingTestData.Privacy(true, false, false))
            .Reply(HttpStatusCode.OK, SharingTestData.Privacy(true, true, false));

        var result = await _service.SetAutoShareAsync(true, null, Ct);

        Assert.True(result.IsSuccess);
        var calls = _handler.CallsTo(Privacy);
        Assert.Equal(new[] { HttpMethod.Get, HttpMethod.Put }, calls.Select(c => c.Method).ToArray());
        Assert.True(Body(calls[1]).GetProperty("acceptsFriendRequests").GetBoolean());
    }

    [Fact]
    public async Task SetAutoShareAsync_Success_RaisesPrivacyChangedWithConfirmedSettings()
    {
        var raised = new List<PrivacySettingsChangedEventArgs>();
        _handler.Route(Privacy).Reply(HttpStatusCode.OK, SharingTestData.Privacy(true, false, false));
        await _service.GetPrivacyAsync(Ct);
        _service.PrivacyChanged += (_, e) => raised.Add(e);
        _handler.Route(Privacy).Reply(HttpStatusCode.OK, SharingTestData.Privacy(true, false, false))
            .Reply(HttpStatusCode.OK, SharingTestData.Privacy(true, false, true));

        var result = await _service.SetAutoShareAsync(null, true, Ct);

        Assert.True(result.IsSuccess);
        var single = Assert.Single(raised);
        Assert.Equal(Ana, single.AccountId);
        Assert.True(single.Settings.AutoShareWeeklyGoals);
        Assert.False(single.Settings.AutoShareAchievements);
    }
}
