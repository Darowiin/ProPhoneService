using System.Security.Cryptography;

namespace ProPhoneService.Domain.Model;

/// <summary>
/// Выдача и чтение одноразовых резервных кодов
/// </summary>
public static class RecoveryCode
{
    /// <summary>
    /// Выдать резервный код и сохранить его хэш в аккаунте
    /// </summary>
    public static string Issue(Account account)
    {
        var secret = RandomNumberGenerator.GetBytes(16);
        account.RecoveryCodeHash = SHA256.HashData(secret);
        account.RecoveryConfirmationHash = null;
        account.RecoveryExpiresAt = null;
        account.RecoveryAttempts = 0;

        return string.Join("-", Convert.ToHexString(secret).Chunk(4).Select(group => new string(group)));
    }

    /// <summary>
    /// Получить байты резервного кода или null при неверном формате
    /// </summary>
    public static byte[]? Parse(string input)
    {
        var hex = input.Trim().Replace("-", "");
        return hex.Length == 32 && hex.All(char.IsAsciiHexDigit) ? Convert.FromHexString(hex) : null;
    }
}
