using ProPhoneService.Domain.Model;

namespace ProPhoneService.Domain.Repositories;

/// <summary>
/// Репозиторий одноразовых кодов подтверждения
/// </summary>
public interface IAuthCodeRepository : IRepository<AuthCode>
{
    /// <summary>
    /// Выполнить операцию в транзакции, сериализуя запросы для одного получателя VK
    /// </summary>
    Task<T> ExecuteForRecipientAsync<T>(string recipientId, Func<Task<T>> operation,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Найти запись кода по привязке или <c>null</c>, если не запрашивался
    /// </summary>
    Task<AuthCode?> GetByBindingIdAsync(Guid bindingId, CancellationToken cancellationToken = default);
}
