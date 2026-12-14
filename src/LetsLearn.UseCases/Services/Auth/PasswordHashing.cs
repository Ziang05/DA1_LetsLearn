using System.Security.Cryptography;

namespace LetsLearn.UseCases.Services.Auth;

/// <summary>Hashes new passwords with salted PBKDF2 and verifies legacy SHA-256 hashes during migration.</summary>
public static class PasswordHashing
{
    private const int Iterations = 310_000;
    private const int SaltSize = 16;
    private const int HashSize = 32;
    private const string Prefix = "pbkdf2-sha256";

    public static string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, HashSize);
        return $"{Prefix}${Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    public static bool Verify(string password, string storedHash, out bool needsRehash)
    {
        needsRehash = false;
        if (storedHash.StartsWith($"{Prefix}$", StringComparison.Ordinal))
        {
            var parts = storedHash.Split('$');
            if (parts.Length != 4 || !int.TryParse(parts[1], out var iterations) || iterations < 1 || iterations > Iterations * 2)
                return false;

            try
            {
                var salt = Convert.FromBase64String(parts[2]);
                var expected = Convert.FromBase64String(parts[3]);
                if (salt.Length < SaltSize || expected.Length != HashSize) return false;
                var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, expected.Length);
                needsRehash = iterations < Iterations;
                return CryptographicOperations.FixedTimeEquals(actual, expected);
            }
            catch (FormatException)
            {
                return false;
            }
        }

        // Existing accounts use unsalted SHA-256. Accept once, then upgrade on successful login.
        try
        {
            var expected = Convert.FromBase64String(storedHash);
            var actual = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(password));
            if (expected.Length != actual.Length) return false;
            var valid = CryptographicOperations.FixedTimeEquals(actual, expected);
            needsRehash = valid;
            return valid;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
