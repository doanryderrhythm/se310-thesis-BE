using AuthApi.Common;
using AuthApi.Features.Auth;
using Xunit;

namespace AuthApi.UnitTests;

public sealed class AuthValidationAndResetTests
{
    [Theory]
    [InlineData("+84 912 345 678", "0912345678", true)]
    [InlineData("84912345678", "0912345678", true)]
    [InlineData("0912.345.678", "0912345678", true)]
    [InlineData(" 0381-234-567 ", "0381234567", true)]
    [InlineData("0561234567", "0561234567", true)]
    [InlineData("0791234567", "0791234567", true)]
    [InlineData("0811234567", "0811234567", true)]
    [InlineData("0212345678", "0212345678", false)]
    [InlineData("091234567", "091234567", false)]
    [InlineData("09123456789", "09123456789", false)]
    [InlineData("   ", null, false)]
    public void PhoneNumbers_NormalizeAndValidateMobile(string? raw, string? expectedNormalized, bool expectedValid)
    {
        var normalized = PhoneNumbers.Normalize(raw);
        Assert.Equal(expectedNormalized, normalized);
        Assert.Equal(expectedValid, PhoneNumbers.IsValidMobile(normalized));
    }

    [Fact]
    public void AccountValidator_IsValidPassword_ChecksMinLengthAndMax72Utf8Bytes()
    {
        Assert.False(AccountValidator.IsValidPassword(null));
        Assert.False(AccountValidator.IsValidPassword("1234567"));
        Assert.True(AccountValidator.IsValidPassword("12345678"));
        Assert.True(AccountValidator.IsValidPassword(new string('a', 72)));
        Assert.False(AccountValidator.IsValidPassword(new string('a', 73)));

        // 'ă' is 2 UTF-8 bytes => 36 chars = 72 bytes (valid), 37 chars = 74 bytes (invalid)
        Assert.True(AccountValidator.IsValidPassword(new string('ă', 36)));
        Assert.False(AccountValidator.IsValidPassword(new string('ă', 37)));

        // 'ộ' is 3 UTF-8 bytes => 24 chars = 72 bytes (valid), 25 chars = 75 bytes (invalid)
        Assert.True(AccountValidator.IsValidPassword(new string('ộ', 24)));
        Assert.False(AccountValidator.IsValidPassword(new string('ộ', 25)));
    }

    [Fact]
    public void PasswordResetService_GenerateOtpAndHashCode_AreWellFormedAndDeterministic()
    {
        var otp = PasswordResetService.GenerateOtpCode();
        Assert.Equal(6, otp.Length);
        Assert.All(otp, ch => Assert.True(char.IsAsciiDigit(ch)));

        var hash1 = PasswordResetService.HashCode("123456");
        var hash2 = PasswordResetService.HashCode("123456");
        var hashOther = PasswordResetService.HashCode("654321");

        Assert.Equal(64, hash1.Length);
        Assert.Equal(hash1, hash2);
        Assert.NotEqual(hash1, hashOther);
        Assert.All(hash1, ch => Assert.True((ch is >= '0' and <= '9') || (ch is >= 'a' and <= 'f')));
    }
}
