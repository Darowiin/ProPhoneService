namespace ProPhoneService.Application.Contracts;

/// <summary>
/// Страница результатов поиска клиентов
/// </summary>
public sealed class MasterClientsPage
{
    /// <summary>
    /// Клиенты текущей страницы
    /// </summary>
    public required IReadOnlyList<MasterClientDto> Items { get; init; }

    /// <summary>
    /// Общее количество клиентов с учётом поиска
    /// </summary>
    public int Total { get; init; }

    /// <summary>
    /// Размер страницы
    /// </summary>
    public int PageSize { get; init; }
}
