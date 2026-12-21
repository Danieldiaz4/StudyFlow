using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Models;
using StudyFlow.Tests.Fakes;
using StudyFlow.ViewModel;

namespace StudyFlow.Tests;

public sealed class UserAvatarModelTests
{
    private readonly FakeAccountService _accounts = new();
    private readonly FakeNavigationService _navigation = new();

    private UserAvatarModel Create() => new(_accounts, _navigation, NullLogger<UserAvatarModel>.Instance);

    // Sin cuenta: «Tú» y la semilla local; con cuenta, su nombre y su Id (nunca el correo). Si la lectura falla, no lanza.
    [Theory]
    [InlineData(false, false, "Tú", UserAvatarModel.LocalSeed)]
    [InlineData(true, false, "Lucía", "0000000000000000000000000000000a")]
    [InlineData(false, true, "Tú", UserAvatarModel.LocalSeed)]
    public async Task RefreshAsync_AccountState_SetsNameAndSeed(bool signedIn, bool fails, string name, string seed)
    {
        if (signedIn) _accounts.Current = new AccountInfo(Guid.Parse(seed), "lucia@example.com", "Lucía");
        if (fails) _accounts.GetCurrentError = new IOException("almacén");
        var model = Create();

        await model.RefreshAsync();

        Assert.Equal(name, model.Name);
        Assert.Equal(seed, model.Seed);
    }

    // Tú ya en la pila (p. ej. Tú → Cuenta): tocar el avatar o la tarjeta del menú no apila otro Tú.
    [Fact]
    public async Task OpenProfileCommand_ProfileAlreadyOpen_DoesNotNavigate()
    {
        _navigation.OpenRoutes.Add(ProfileViewModel.Route);

        await Create().OpenProfileCommand.ExecuteAsync();

        Assert.Empty(_navigation.Navigations);
    }
}
