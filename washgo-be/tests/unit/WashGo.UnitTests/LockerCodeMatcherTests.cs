using WashGo.Domain.Entities.WashOrder;
using Xunit;

namespace WashGo.UnitTests;

public class LockerCodeMatcherTests
{
    [Theory]
    [InlineData("AB12CD", "AB12CD", true, true)]
    [InlineData(" ab12cd ", "AB12CD", true, true)]    // trimmed, any case
    [InlineData("ab12cd", "AB12CD", false, false)]    // QR payloads stay case-sensitive
    [InlineData("AB12CE", "AB12CD", true, false)]
    [InlineData("AB12C", "AB12CD", true, false)]      // shorter
    [InlineData("AB12CDE", "AB12CD", true, false)]    // longer
    [InlineData("", "AB12CD", true, false)]
    [InlineData(null, "AB12CD", true, false)]
    [InlineData("AB12CD", null, true, false)]
    [InlineData("", "", true, false)]                 // an order without a code never matches
    public void Matches_only_the_exact_code(string? input, string? expected, bool ignoreCase, bool result)
    {
        Assert.Equal(result, LockerCodeMatcher.Matches(input, expected, ignoreCase));
    }
}
