namespace ProPhoneService.Application.Services;

/// <summary>
/// Хранилище refresh-токенов: выдача, однократное погашение (ротация)
/// </summary>
public interface IRefreshTokenStore
{
    /// <summary>
    /// Выдать refresh-токен для аккаунта с указанным сроком жизни
    /// </summary>
    string Issue(Guid accountId, DateTimeOffset expiresAtUtc, int sessionVersion = 0);

    /// <summary>
    /// Погасить токен (ротация) и вернуть данные сессии;
    /// <c>null</c>, если токен не найден, уже погашен (повторное использование) или истёк
    /// </summary>
    RefreshTokenSession? TryConsume(string? token);
}
