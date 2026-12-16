namespace ProPhoneService.Application.Services;

/// <summary>
/// Данные сессии, связанной с refresh-токеном
/// </summary>
public sealed class RefreshTokenSession
{
    /// <summary>
    /// Идентификатор аккаунта
    /// </summary>
    public required Guid AccountId { get; init; }

    /// <summary>
    /// Версия сессии на момент выдачи токена
    /// </summary>
    public required int SessionVersion { get; init; }

    /// <summary>
    /// Момент истечения refresh-токена (UTC)
    /// </summary>
    public required DateTimeOffset ExpiresAtUtc { get; init; }
}
