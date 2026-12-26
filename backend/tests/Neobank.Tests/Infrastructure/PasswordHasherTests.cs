using Neobank.Api.Infrastructure;

namespace Neobank.Tests.Infrastructure;

public class PasswordHasherTests
{
    [Fact]
    public void HashAndVerify_ReturnTrueForMatchingPassword()
    {
        var hash = PasswordHasher.Hash("correct horse battery staple");

        Assert.True(PasswordHasher.Verify("correct horse battery staple", hash));
    }

    [Fact]
    public void Verify_ReturnFalseForDifferentPassword()
    {
        var hash = PasswordHasher.Hash("correct horse battery staple");

        Assert.False(PasswordHasher.Verify("wrong password", hash));
    }

    [Fact]
    public void Hash_UsesNewSaltForDifferentCalls()
    {
        var first = PasswordHasher.Hash("same password");
        var second = PasswordHasher.Hash("same password");

        Assert.NotEqual(first, second);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-password-hash")]
    [InlineData("$pbkdf2-sha256$not-an-integer$c2FsdA$aGFzaA")]
    public void Verify_ReturnFalseForMalformedHash(string hash)
    {
        Assert.False(PasswordHasher.Verify("password", hash));
    }
}
