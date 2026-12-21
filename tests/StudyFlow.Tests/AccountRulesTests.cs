using System.Linq;
using StudyFlow.Models;

namespace StudyFlow.Tests;

public sealed class AccountRulesTests
{
    [Theory]
    [InlineData("a.b+c@sub.dominio.es", true)]
    [InlineData("sinarroba", false)]
    [InlineData("a@b@c.es", false)]
    [InlineData("ana @x.es", false)]
    public void ValidateEmail_Format_AcceptsOnlyWellFormedAddresses(string email, bool valid) =>
        Assert.Equal(valid, AccountRules.ValidateEmail(email) is null);

    [Theory]
    [InlineData(7, false)]
    [InlineData(8, true)]
    [InlineData(128, true)]
    [InlineData(129, false)]
    public void ValidatePassword_LengthBoundaries_AcceptsOnlyEightToOneTwentyEight(int length, bool valid)
    {
        var password = new string('x', length);

        Assert.Equal(valid, AccountRules.ValidatePassword(password) is null);
    }

    [Fact]
    public void ValidateDisplayName_ThirtyCombiningSequences_CountsGraphemesNotCodeUnits()
    {
        // «e» + acento combinado: dos caracteres UTF-16 por elemento de texto.
        var thirty = string.Concat(Enumerable.Repeat("é", AccountRules.DisplayNameMaxLength));
        var thirtyOne = string.Concat(Enumerable.Repeat("é", AccountRules.DisplayNameMaxLength + 1));

        Assert.Equal(AccountRules.DisplayNameMaxLength * 2, thirty.Length);
        Assert.Null(AccountRules.ValidateDisplayName(thirty));
        Assert.NotNull(AccountRules.ValidateDisplayName(thirtyOne));
    }

    [Theory]
    [InlineData(" 123 456 ", "123456")]
    [InlineData("12\t34\n56", "123456")]
    [InlineData(null, "")]
    public void NormalizeCode_Whitespace_IsRemoved(string? code, string expected) =>
        Assert.Equal(expected, AccountRules.NormalizeCode(code));

    [Theory]
    [InlineData("12345")]
    [InlineData("12345a")]
    [InlineData("١٢٣٤٥٦")]
    [InlineData("１２３４５６")]
    public void ValidateCode_NotSixAsciiDigits_IsRejected(string code) =>
        Assert.NotNull(AccountRules.ValidateCode(code));
}
