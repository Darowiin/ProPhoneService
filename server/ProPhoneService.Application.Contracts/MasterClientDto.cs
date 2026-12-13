namespace ProPhoneService.Application.Contracts;

/// <summary>
/// Клиент мастерской и его обращения
/// </summary>
public sealed class MasterClientDto
{
    /// <summary>
    /// Идентификатор клиента
    /// </summary>
    public required Guid Id { get; init; }

    /// <summary>
    /// Имя клиента
    /// </summary>
    public required string Name { get; init; }

    /// <summary>
    /// Сохранённый номер телефона
    /// </summary>
    public string? Phone { get; init; }

    /// <summary>
    /// Количество заявок клиента за всё время
    /// </summary>
    public int OrderCount { get; init; }

    /// <summary>
    /// Время создания последней заявки (UTC)
    /// </summary>
    public DateTime? LastOrderAt { get; init; }
}
