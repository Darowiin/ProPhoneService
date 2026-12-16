using Microsoft.EntityFrameworkCore;
using ProPhoneService.Domain.Model;
using ProPhoneService.Domain.Repositories;
using ProPhoneService.Domain.Shared.Enum;

namespace ProPhoneService.Infrastructure.EfCore.Repositories;

/// <summary>
/// EF Core реализация <see cref="IClientRepository"/>
/// </summary>
public class ClientRepository(ProPhoneServiceDbContext context) : EfRepository<Client>(context), IClientRepository
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<ClientSummary>> GetPageAsync(
        string? search,
        int skip = 0,
        int take = 25,
        CancellationToken cancellationToken = default)
    {
        ValidatePage(skip, take);

        return await FilterClients(search)
            .OrderBy(client => client.Name)
            .ThenBy(client => client.Id)
            .Skip(skip)
            .Take(take)
            .Select(client => new ClientSummary
            {
                Id = client.Id,
                Name = client.Name,
                Phone = client.Phone,
                OrderCount = client.RepairOrders.Count,
                LastOrderAt = client.RepairOrders.Max(order => (DateTime?)order.CreatedAt),
            })
            .ToListAsync(cancellationToken);
    }

    /// <inheritdoc />
    public Task<int> CountAsync(string? search, CancellationToken cancellationToken = default) =>
        FilterClients(search).CountAsync(cancellationToken);

    private IQueryable<Client> FilterClients(string? search)
    {
        var clients = Set.Where(client => !Context.Set<Account>()
            .Any(account => account.ClientId == client.Id && account.Role == AccountRole.Master));

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            var pattern = "%" + term.Replace("!", "!!").Replace("%", "!%").Replace("_", "!_") + "%";
            var digits = term.All(c => char.IsAsciiDigit(c) || char.IsWhiteSpace(c) || "+()-".Contains(c))
                ? string.Concat(term.Where(char.IsAsciiDigit))
                : "";

            if (digits.Length == 11 && digits[0] == '8')
            {
                digits = "7" + digits[1..];
            }

            clients = clients.Where(client => EF.Functions.ILike(client.Name, pattern, "!")
                || (digits.Length > 0 && client.Phone != null && client.Phone.Contains(digits)));
        }

        return clients;
    }

    /// <inheritdoc />
    public Task<Client?> GetByPhoneAsync(string phone, CancellationToken cancellationToken = default)
    {
        return Set.FirstOrDefaultAsync(x => x.Phone == phone, cancellationToken);
    }

    /// <inheritdoc />
    public Task LockPhoneAsync(string phone, CancellationToken cancellationToken = default) =>
        Context.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({phone}, 2))", cancellationToken);
}
