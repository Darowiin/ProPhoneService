using ProPhoneService.Domain.Model;

namespace ProPhoneService.Domain.Repositories;

/// <summary>
/// Репозиторий клиентов мастерской
/// </summary>
public interface IClientRepository : IRepository<Client>
{
    /// <summary>
    /// Получить страницу клиентов с количеством и датой обращений, отсортированную по имени
    /// </summary>
    /// <param name="search">Имя, номер телефона или их часть</param>
    Task<IReadOnlyList<ClientSummary>> GetPageAsync(
        string? search,
        int skip = 0,
        int take = 25,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Подсчитать клиентов с учётом поиска по имени или телефону
    /// </summary>
    Task<int> CountAsync(string? search, CancellationToken cancellationToken = default);

    /// <summary>
    /// Найти клиента по телефону или <c>null</c>, если не найден
    /// </summary>
    Task<Client?> GetByPhoneAsync(string phone, CancellationToken cancellationToken = default);

    /// <summary>
    /// Заблокировать номер до завершения транзакции регистрации клиента
    /// </summary>
    Task LockPhoneAsync(string phone, CancellationToken cancellationToken = default);
}
