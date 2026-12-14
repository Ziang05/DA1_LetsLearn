using System.Security.Cryptography;
using System.Text;
using LetsLearn.UseCases.Services.Auth;

namespace LetsLearn.Test.Services;

public class PasswordHashingTests
{
    [Fact]
    public void HashUsesUniqueSaltAndVerifiesCorrectPassword()
    {
        var first = PasswordHashing.Hash("correct horse battery staple");
        var second = PasswordHashing.Hash("correct horse battery staple");

        Assert.StartsWith("pbkdf2-sha256$", first);
        Assert.NotEqual(first, second);
        Assert.True(PasswordHashing.Verify("correct horse battery staple", first, out var needsRehash));
        Assert.False(needsRehash);
        Assert.False(PasswordHashing.Verify("wrong password", first, out _));
    }

    [Fact]
    public void LegacySha256HashVerifiesAndRequestsUpgrade()
    {
        var legacy = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes("legacy password")));

        Assert.True(PasswordHashing.Verify("legacy password", legacy, out var needsRehash));
        Assert.True(needsRehash);
        Assert.False(PasswordHashing.Verify("wrong password", legacy, out _));
    }
}
