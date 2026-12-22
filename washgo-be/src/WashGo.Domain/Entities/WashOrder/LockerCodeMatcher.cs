using System.Security.Cryptography;
using System.Text;

namespace WashGo.Domain.Entities.WashOrder
{
    /// <summary>
    /// Compares a locker code typed or scanned by a user with the stored code in constant time, so the response
    /// time does not reveal how many leading characters were right. Input is trimmed; codes are ASCII.
    /// </summary>
    public static class LockerCodeMatcher
    {
        public static bool Matches(string? input, string? expected, bool ignoreCase)
        {
            if (string.IsNullOrWhiteSpace(input) || string.IsNullOrEmpty(expected))
                return false;
            var actual = input.Trim();
            if (ignoreCase)
            {
                actual = actual.ToUpperInvariant();
                expected = expected.ToUpperInvariant();
            }
            return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(actual), Encoding.UTF8.GetBytes(expected));
        }
    }
}
