using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Helpers;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;

namespace StudyFlow.Tests;

public sealed class SecureAccountSessionStoreTests
{
    private static readonly DateTimeOffset Expiry = new(2026, 11, 13, 10, 15, 0, TimeSpan.Zero);
    private static readonly Guid AnaId = FakeApiHandler.AnaId;
    private readonly FakeSecureStorage _secure = new();
    private readonly FakePreferences _preferences = new();
    private readonly SecureAccountSessionStore _store;

    public SecureAccountSessionStoreTests()
    {
        _store = new SecureAccountSessionStore(_secure, _preferences, NullLogger<SecureAccountSessionStore>.Instance);
    }

    private static AccountSession Session(string refreshToken = "refresh-1") =>
        new(AnaId, "ana@studyflow.test", "Ana", "access-1", Expiry, refreshToken);

    [Fact]
    public async Task SaveThenLoad_RoundTrip_ReturnsSameSession()
    {
        var session = Session();

        Assert.True(await _store.SaveAsync(session));
        var loaded = await _store.LoadAsync();

        Assert.Equal(AccountSessionLoadStatus.Loaded, loaded.Status);
        Assert.Equal(session, loaded.Session);
    }

    [Fact]
    public async Task SaveAsync_KeepsOnlyAccountIdInPreferences()
    {
        _store.SetLastLinkedAccountId(AnaId);
        await _store.SaveAsync(Session());

        Assert.False(_preferences.ContainsKey(SecureAccountSessionStore.SessionKey));
        Assert.Equal(AnaId.ToString("D"), _preferences.Get(SecureAccountSessionStore.LastLinkedAccountKey, string.Empty));
        Assert.True(_secure.Contains(SecureAccountSessionStore.SessionKey));
    }

    [Fact]
    public async Task LoadAsync_CorruptJson_ReturnsNoSessionAndRemovesKey()
    {
        _secure.Put(SecureAccountSessionStore.SessionKey, "{ no es json");

        var loaded = await _store.LoadAsync();

        Assert.Equal(AccountSessionLoadStatus.NoSession, loaded.Status);
        Assert.Null(loaded.Session);
        Assert.False(_secure.Contains(SecureAccountSessionStore.SessionKey));
    }

    [Fact]
    public async Task LoadAsync_SecureStorageThrows_ReturnsReadFailedKeepsKeyAndDoesNotRemove()
    {
        _secure.Put(SecureAccountSessionStore.SessionKey, "{}");
        _secure.GetError = new InvalidOperationException("llave del sistema perdida");

        var loaded = await _store.LoadAsync();

        Assert.Equal(AccountSessionLoadStatus.ReadFailed, loaded.Status);
        Assert.Null(loaded.Session);
        Assert.True(_secure.Contains(SecureAccountSessionStore.SessionKey));
        Assert.Equal(0, _secure.RemoveCalls);
    }

    [Fact]
    public async Task SaveAsync_CannotRemoveSignedOutMark_ReturnsFalseAndSessionIsDiscardedOnReopen()
    {
        var preferences = new FaultyPreferences();
        preferences.Set(SecureAccountSessionStore.SignedOutKey, true);
        var store = new SecureAccountSessionStore(_secure, preferences, NullLogger<SecureAccountSessionStore>.Instance);
        preferences.RemoveError = new InvalidOperationException("preferencias bloqueadas");

        var saved = await store.SaveAsync(Session());

        Assert.False(saved);
        // Sin la marca quitada, la sesión que quedó en SecureStorage no se da por válida al reabrir la app.
        preferences.RemoveError = null;
        Assert.Equal(AccountSessionLoadStatus.NoSession, (await store.LoadAsync()).Status);
        Assert.False(_secure.Contains(SecureAccountSessionStore.SessionKey));
    }

    [Fact]
    public async Task ClearAsync_KeepsLastLinkedAccountId()
    {
        _store.SetLastLinkedAccountId(AnaId);
        await _store.SaveAsync(Session());

        await _store.ClearAsync();

        Assert.Equal(AccountSessionLoadStatus.NoSession, (await _store.LoadAsync()).Status);
        Assert.Equal(AnaId, _store.GetLastLinkedAccountId());
    }

    [Fact]
    public async Task ClearAsync_RemovalFails_LoadAsyncReturnsNoSessionAndRetriesRemoval()
    {
        await _store.SaveAsync(Session());
        _secure.RemoveError = new InvalidOperationException("borrado rechazado");

        await _store.ClearAsync();

        Assert.True(_preferences.Get(SecureAccountSessionStore.SignedOutKey, false));
        Assert.Equal(AccountSessionLoadStatus.NoSession, (await _store.LoadAsync()).Status);
        Assert.True(_secure.Contains(SecureAccountSessionStore.SessionKey));

        _secure.RemoveError = null;
        Assert.Equal(AccountSessionLoadStatus.NoSession, (await _store.LoadAsync()).Status);
        Assert.False(_secure.Contains(SecureAccountSessionStore.SessionKey));
    }

    [Fact]
    public async Task LoadAsync_SessionSavedWithoutEmailConfirmed_LoadsAsValidUnconfirmedSession()
    {
        // JSON tal como lo guardaba la app antes de la confirmación del correo.
        _secure.Put(SecureAccountSessionStore.SessionKey,
            $"{{\"accountId\":\"{AnaId:D}\",\"email\":\"ana@studyflow.test\",\"displayName\":\"Ana\"," +
            "\"accessToken\":\"access-1\",\"accessTokenExpiresAtUtc\":\"2026-11-13T10:15:00+00:00\",\"refreshToken\":\"refresh-1\"}");

        var loaded = await _store.LoadAsync();

        Assert.Equal(AccountSessionLoadStatus.Loaded, loaded.Status);
        Assert.Equal(Session(), loaded.Session);
        Assert.False(loaded.Session!.EmailConfirmed);
        Assert.True(_secure.Contains(SecureAccountSessionStore.SessionKey));
    }
}
