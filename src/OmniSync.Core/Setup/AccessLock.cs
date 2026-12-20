using System.Security.Cryptography;
using System.Text.Json;

namespace OmniSync.Core.Setup;

/// <summary>
/// El candado de la carpeta de una persona. Guarda solo una huella de la contraseña (nunca la contraseña),
/// calculada con un algoritmo lento para que probar contraseñas ajenas cueste.
/// </summary>
/// <remarks>Es un candado de la aplicación, no un cifrado: los archivos no se modifican.</remarks>
public sealed record AccessLock(int Version, int Iterations, string Salt, string Hash)
{
    public const int MinLength = 8;

    private const int CurrentVersion = 1;
    private const int SaltSize = 16;
    private const int HashSize = 32;

    /// <summary>Vueltas con las que se crean candados nuevos. Solo las pruebas lo bajan, para no esperar.</summary>
    public static int DefaultIterations { get; set; } = 600_000;

    /// <summary>Null si la contraseña sirve; si no, el motivo.</summary>
    public static string? Check(string? password) =>
        password is null || password.Length < MinLength
            ? $"La contraseña necesita al menos {MinLength} caracteres."
            : null;

    public static AccessLock Create(string password)
    {
        ArgumentNullException.ThrowIfNull(password);
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        return new AccessLock(
            CurrentVersion, DefaultIterations, Convert.ToBase64String(salt), Convert.ToBase64String(Derive(password, salt, DefaultIterations)));
    }

    public bool Verify(string password)
    {
        ArgumentNullException.ThrowIfNull(password);
        return CryptographicOperations.FixedTimeEquals(
            Derive(password, Convert.FromBase64String(Salt), Iterations), Convert.FromBase64String(Hash));
    }

    public string ToJson() => JsonSerializer.Serialize(this);

    /// <summary>Null si el texto no es un candado válido: nunca se debe tratar como «no hay candado».</summary>
    public static AccessLock? Parse(string json)
    {
        try
        {
            var read = JsonSerializer.Deserialize<AccessLock>(json);
            return read is { Version: CurrentVersion, Iterations: > 0 }
                && Convert.FromBase64String(read.Salt).Length == SaltSize
                && Convert.FromBase64String(read.Hash).Length == HashSize
                ? read
                : null;
        }
        catch (Exception error) when (error is JsonException or FormatException or ArgumentNullException)
        {
            return null;
        }
    }

    private static byte[] Derive(string password, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, HashSize);
}
