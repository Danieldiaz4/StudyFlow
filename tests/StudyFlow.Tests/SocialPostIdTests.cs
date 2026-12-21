using System.Security.Cryptography;
using System.Text;
using StudyFlow.Helpers;

namespace StudyFlow.Tests;

public sealed class SocialPostIdTests
{
    private static readonly Guid Account = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid OtherAccount = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly DateOnly Week = new(2026, 11, 9);

    /// <summary>Fórmula del contrato, replicada a mano en el test: 16 bytes de SHA-256 con bits de versión 8 y variante.</summary>
    private static Guid ExpectedFromKey(string key)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        var bytes = hash.AsSpan(0, 16).ToArray();
        bytes[7] = (byte)((bytes[7] & 0x0F) | 0x80);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes);
    }

    [Fact]
    public void ForAchievement_DifferentAccount_ReturnsDifferentId()
    {
        Assert.NotEqual(SocialPostId.ForAchievement(Account, "first-session"), SocialPostId.ForAchievement(OtherAccount, "first-session"));
    }

    [Fact]
    public void ForAchievement_AndWeeklyGoal_NeverCollide()
    {
        Assert.NotEqual(SocialPostId.ForAchievement(Account, "weekly-goal"), SocialPostId.ForWeeklyGoal(Account, Week));
    }

    [Fact]
    public void FromKey_FixedVector_MatchesHandComputedSha256()
    {
        // SHA-256("11111111-1111-1111-1111-111111111111|achievement|first-session") = 49dffc30...; con los bits de versión
        // y variante aplicados sobre el orden de bytes de new Guid(bytes), el resultado es este Id fijo.
        var expected = new Guid("30fcdf49-4a78-8ff2-9e90-298c78bc9e5c");

        Assert.Equal(expected, SocialPostId.FromKey("11111111-1111-1111-1111-111111111111|achievement|first-session"));
        Assert.Equal(expected, SocialPostId.ForAchievement(Account, "first-session"));
    }
}
