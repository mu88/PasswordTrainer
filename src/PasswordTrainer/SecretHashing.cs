using System.Text;
using Isopoh.Cryptography.Argon2;

namespace PasswordTrainer;

internal static class SecretHashing
{
    internal static bool VerifyPin(string pin, string expectedHash, byte[] pepper)
    {
        var pinBytes = Encoding.UTF8.GetBytes(pin);
        try
        {
            return Argon2.Verify(expectedHash, pinBytes, pepper);
        }

        // Stryker disable once Block : removing the finally block skips clearing the local PIN bytes
        finally
        {
            // Stryker disable once Statement : clearing local byte arrays is security hygiene not observable from outside the method
            Array.Clear(pinBytes);
        }
    }

    internal static string HashWithClear(byte[] bytes, byte[] pepper)
    {
        // Stryker disable once Block : the try/finally wrapper is security hygiene; removing it would skip Array.Clear which is not observable via the return value
        try
        {
            return Argon2.Hash(bytes, pepper);
        }
        finally
        {
            // Stryker disable once Statement : clearing the passed byte array is security hygiene
            Array.Clear(bytes);
        }
    }
}
