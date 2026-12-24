using System.Text;

namespace CityConnection;

public static class SimpleCipher
{
    private const byte Key = 0x5A;
    private const string Prefix = "XOR1:";
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static string Encrypt(string plaintext)
    {
        ArgumentNullException.ThrowIfNull(plaintext);

        var bytes = Encoding.UTF8.GetBytes(plaintext);
        for (var index = 0; index < bytes.Length; index++)
        {
            bytes[index] ^= Key;
        }

        return Prefix + Convert.ToBase64String(bytes);
    }

    public static string Decrypt(string ciphertext)
    {
        ArgumentNullException.ThrowIfNull(ciphertext);
        if (!IsEncrypted(ciphertext))
        {
            throw new InvalidDataException("The value does not use the supported XOR format.");
        }

        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(ciphertext[Prefix.Length..]);
        }
        catch (FormatException exception)
        {
            throw new InvalidDataException("The XOR data is not valid Base64.", exception);
        }

        for (var index = 0; index < bytes.Length; index++)
        {
            bytes[index] ^= Key;
        }

        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException exception)
        {
            throw new InvalidDataException("The decrypted data is not valid UTF-8.", exception);
        }
    }

    public static bool IsEncrypted(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return value.StartsWith(Prefix, StringComparison.Ordinal);
    }
}
