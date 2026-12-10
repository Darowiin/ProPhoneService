namespace ProPhoneService.Infrastructure.EfCore;

/// <summary>
/// Результат запроса или подтверждения восстановления через VK
/// </summary>
public enum RecoveryResult
{
    /// <summary>
    /// Операция выполнена
    /// </summary>
    Success,

    /// <summary>
    /// Данные восстановления недействительны
    /// </summary>
    Invalid,

    /// <summary>
    /// Повторная попытка временно ограничена
    /// </summary>
    Wait,

    /// <summary>
    /// Профиль VK уже привязан к кабинету
    /// </summary>
    RecipientUnavailable,
}
