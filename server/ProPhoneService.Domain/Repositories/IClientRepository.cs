using ProPhoneService.Domain.Model;

namespace ProPhoneService.Domain.Repositories;

/// <summary>
/// Репозиторий клиентов мастерской
/// </summary>
public interface IClientRepository : IRepository<Client>
{
    /// <summary>
    /// Найти клиента по телефону или <c>null</c>, если не найден
    /// </summary>
    Task<Client?> GetByPhoneAsync(string phone, CancellationToken cancellationToken = default);

    /// <summary>
    /// Заблокировать номер до завершения транзакции регистрации клиента
    /// </summary>
    Task LockPhoneAsync(string phone, CancellationToken cancellationToken = default);
}
