using SystemGuardian.Core.Platform.Windows;
using Xunit;

namespace SystemGuardian.Windows.Tests;

/// <summary>
/// UserAssist evidence must be exact or absent: valid FILETIMEs only, ROT13
/// decoding correct, and the store read never throws. Anything else is
/// unknown — never estimated.
/// </summary>
public sealed class UserAssistTests
{
    [Fact]
    public void Rot13_is_an_involution_with_known_vectors()
    {
        Assert.Equal("Uryyb", UserAssist.Rot13("Hello"));
        Assert.Equal("Hello", UserAssist.Rot13(UserAssist.Rot13("Hello")));
        Assert.Equal(@"C:\Path\File.exe", UserAssist.Rot13(UserAssist.Rot13(@"C:\Path\File.exe")));
        Assert.Equal("123", UserAssist.Rot13("123")); // non-letters untouched
    }

    [Fact]
    public void ParseLastRun_accepts_only_plausible_filetimes()
    {
        var now = DateTime.Now;
        var valid = new byte[16];
        Array.Copy(BitConverter.GetBytes(now.ToFileTime()), 0, valid, 4, 8);
        var parsed = UserAssist.ParseLastRun(valid);
        Assert.NotNull(parsed);
        Assert.True(Math.Abs((parsed!.Value - DateTimeOffset.Now).TotalMinutes) < 5);

        var zero = new byte[16]; // FILETIME 0 → unknown
        Assert.Null(UserAssist.ParseLastRun(zero));

        Assert.Null(UserAssist.ParseLastRun(new byte[8])); // truncated

        var ancient = new byte[16]; // 1980 → outside the range guard
        Array.Copy(BitConverter.GetBytes(new DateTime(1980, 1, 1).ToFileTime()), 0, ancient, 4, 8);
        Assert.Null(UserAssist.ParseLastRun(ancient));

        var future = new byte[16]; // +2 years → outside the range guard
        Array.Copy(BitConverter.GetBytes(DateTime.Now.AddYears(2).ToFileTime()), 0, future, 4, 8);
        Assert.Null(UserAssist.ParseLastRun(future));
    }

    [Fact]
    public void ReadLastUsed_never_throws_and_returns_plausible_values()
    {
        var map = UserAssist.ReadLastUsed();
        Assert.NotNull(map);
        var cutoff = DateTimeOffset.UtcNow.AddYears(-25);
        var horizon = DateTimeOffset.UtcNow.AddDays(1);
        foreach (var kv in map)
        {
            Assert.False(string.IsNullOrWhiteSpace(kv.Key));
            Assert.InRange(kv.Value, cutoff, horizon);
        }
    }
}
