using Tracking.Api.Services;
using Xunit;

namespace Tracking.Tests;

public class TrackingTokenGeneratorTests
{
    [Fact]
    public void GenerateToken_Returns43CharacterBase64Url()
    {
        var generator = new TrackingTokenGenerator();

        var token = generator.GenerateToken();

        Assert.Equal(43, token.Length);
        Assert.DoesNotContain("+", token);
        Assert.DoesNotContain("/", token);
        Assert.DoesNotContain("=", token);
    }

    [Fact]
    public void GenerateToken_ProducesDistinctTokens()
    {
        var generator = new TrackingTokenGenerator();

        var tokens = Enumerable.Range(0, 100).Select(_ => generator.GenerateToken()).ToHashSet();

        Assert.Equal(100, tokens.Count);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("short", false)]
    [InlineData("has+slash_and/symbols-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", false)]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", true)]
    public void IsValidFormat_RecognizesBase64UrlTokenFormat(string? token, bool expected)
    {
        Assert.Equal(expected, TokenHasher.IsValidFormat(token));
    }

    [Fact]
    public void Hash_Returns64LowercaseHexCharacters()
    {
        var token = new TrackingTokenGenerator().GenerateToken();

        var hash = TokenHasher.Hash(token);

        Assert.Equal(64, hash.Length);
        Assert.All(hash, c => Assert.True(char.IsAsciiHexDigitLower(c)));
    }
}
