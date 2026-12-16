using ProPhoneService.Domain.Shared.Enum;

namespace ProPhoneService.Application.Contracts;

/// <summary>
/// Строка списка заявок мастера с данными для поиска и расчёта показателей
/// </summary>
public record MasterOrderListItemDto(
    Guid Id,
    RepairStatus? Status,
    DeviceDto Device,
    DateTime? PreferredVisitAt,
    DateTime CreatedAt,
    IReadOnlyList<RepairStatusHistoryDto> StatusTimeline)
    : RepairOrderListItemDto(Id, Status, Device, PreferredVisitAt, CreatedAt, StatusTimeline)
{
    /// <summary>
    /// Идентификатор клиента для подсчёта уникальных владельцев заявок
    /// </summary>
    public Guid? ClientId { get; init; }

    /// <summary>
    /// Имя клиента из профиля или заявки
    /// </summary>
    public string? ClientName { get; init; }

    /// <summary>
    /// Описание неисправности из заявки
    /// </summary>
    public string? ProblemDescription { get; init; }
}
