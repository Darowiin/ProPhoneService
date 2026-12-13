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
    /// Имя клиента из профиля или заявки
    /// </summary>
    public string? ClientName { get; init; }

    /// <summary>
    /// Описание неисправности из заявки
    /// </summary>
    public string? ProblemDescription { get; init; }

    /// <summary>
    /// Названия выбранных услуг
    /// </summary>
    public IReadOnlyList<string> ServiceNames { get; init; } = [];

    /// <summary>
    /// Итоговая стоимость ремонта в рублях
    /// </summary>
    public decimal TotalPrice { get; init; }
}
