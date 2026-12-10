using ProPhoneService.Domain.Model;

namespace ProPhoneService.Application.Services;

/// <summary>
/// Исход операции авторизации: успешный (с сессией) или ошибка со статусом и текстом
/// </summary>
/// <param name="Tokens">Выданная сессия (только при успехе)</param>
/// <param name="StatusCode">HTTP-статус для ошибки (задается контроллером)</param>
/// <param name="ErrorTitle">Заголовок ошибки</param>
/// <param name="ErrorDetail">Детальное описание ошибки</param>
public sealed record AuthOutcome(
    AuthTokens? Tokens,
    int StatusCode,
    string? ErrorTitle,
    string? ErrorDetail)
{
    /// <summary>
    /// Активированная заявка для уведомления после фиксации транзакции
    /// </summary>
    internal RepairOrder? ActivatedOrder { get; init; }

    /// <summary>
    /// Новый резервный код для однократного показа клиенту
    /// </summary>
    public string? RecoveryCode { get; init; }

    /// <summary>
    /// Успешный исход с сессией
    /// </summary>
    public static AuthOutcome Success(AuthTokens tokens, RepairOrder? activatedOrder = null) =>
        new(tokens, 200, null, null) { ActivatedOrder = activatedOrder };

    /// <summary>
    /// Успешный исход без создаваемых данных (204)
    /// </summary>
    public static AuthOutcome SuccessNoContent() => new(null, 204, null, null);

    /// <summary>
    /// Ошибка со статусом и описанием
    /// </summary>
    public static AuthOutcome Failure(int statusCode, string title, string detail) =>
        new(null, statusCode, title, detail);
}
