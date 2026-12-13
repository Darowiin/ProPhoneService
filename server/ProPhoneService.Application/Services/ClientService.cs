using MapsterMapper;
using ProPhoneService.Application.Contracts;
using ProPhoneService.Domain.Repositories;

namespace ProPhoneService.Application.Services;

/// <summary>
/// Список клиентов для панели мастера
/// </summary>
public class ClientService(IClientRepository clientRepository, IMapper mapper)
{
    /// <summary>
    /// Получить страницу клиентов и общее количество найденных записей
    /// </summary>
    /// <param name="search">Имя, номер телефона или их часть</param>
    /// <param name="page">Номер страницы (с 1)</param>
    public async Task<MasterClientsPage> GetPageAsync(
        string? search,
        int page,
        CancellationToken cancellationToken = default)
    {
        if (page < 1 || page > OrderPaging.MaxPage)
        {
            throw new ArgumentOutOfRangeException(nameof(page), page, $"Номер страницы должен быть от 1 до {OrderPaging.MaxPage}");
        }

        var total = await clientRepository.CountAsync(search, cancellationToken);
        var clients = await clientRepository.GetPageAsync(
            search,
            skip: (page - 1) * OrderPaging.PageSize,
            take: OrderPaging.PageSize,
            cancellationToken);

        return new MasterClientsPage
        {
            Items = mapper.Map<IReadOnlyList<MasterClientDto>>(clients),
            Total = total,
            PageSize = OrderPaging.PageSize,
        };
    }
}
