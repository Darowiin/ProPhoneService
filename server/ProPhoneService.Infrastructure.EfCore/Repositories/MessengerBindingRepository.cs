using Microsoft.EntityFrameworkCore;
using ProPhoneService.Domain.Model;
using ProPhoneService.Domain.Repositories;
using ProPhoneService.Domain.Shared.Enum;

namespace ProPhoneService.Infrastructure.EfCore.Repositories;

/// <summary>
/// Постоянное хранение привязок, общее для экземпляров API
/// </summary>
public class MessengerBindingRepository(ProPhoneServiceDbContext context)
    : EfRepository<MessengerBinding>(context), IMessengerBindingRepository
{
    /// <inheritdoc />
    public Task<MessengerBinding?> GetByTokenHashAsync(string tokenHash, CancellationToken cancellationToken = default) =>
        Set
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Channel == MessengerChannel.Vk && x.TokenHash == tokenHash, cancellationToken);

    /// <inheritdoc />
    public Task<MessengerBinding?> GetByPhoneAsync(string phone, CancellationToken cancellationToken = default) =>
        CurrentAccountBindings()
            .FirstOrDefaultAsync(x => x.Phone == phone
                && Context.Set<Account>().Any(account => account.Id == x.AccountId
                    && Context.Set<Client>().Any(client => client.Id == account.ClientId && client.Phone == phone)),
                cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<MessengerBinding>> GetByRecipientAsync(string recipientId,
        CancellationToken cancellationToken = default) =>
        await CurrentAccountBindings()
            .Where(x => x.RecipientId == recipientId)
            .Take(2)
            .ToListAsync(cancellationToken);

    /// <inheritdoc />
    public Task<MessengerBinding?> GetByClientIdAsync(Guid clientId, CancellationToken cancellationToken = default) =>
        CurrentAccountBindings()
            .FirstOrDefaultAsync(x => Context.Set<Account>().Any(a => a.Id == x.AccountId && a.ClientId == clientId),
                cancellationToken);

    private IQueryable<MessengerBinding> CurrentAccountBindings()
    {
        var linked = Set.AsNoTracking().Where(x => x.Channel == MessengerChannel.Vk
            && x.AccountId != null && x.RecipientId != null && x.LinkedAt != null);

        return linked.Where(x => x.Id == linked.Where(other => other.AccountId == x.AccountId)
            .OrderByDescending(other => other.LinkedAt).ThenByDescending(other => other.Id)
            .Select(other => other.Id).First());
    }

    /// <inheritdoc />
    public Task<MessengerBinding?> GetByOrderAsync(Guid orderId, CancellationToken cancellationToken = default) =>
        Set
            .AsNoTracking()
            .Where(x => x.Channel == MessengerChannel.Vk && x.OrderId == orderId
                && x.RecipientId != null && x.LinkedAt != null)
            .OrderByDescending(x => x.LinkedAt)
                .ThenByDescending(x => x.Id)
            .FirstOrDefaultAsync(cancellationToken);

    /// <inheritdoc />
    public async Task<bool> TryBindAsync(string tokenHash, MessengerChannel channel, string recipientId,
        DateTime nowUtc, CancellationToken cancellationToken = default)
    {
        await using var transaction = await Context.Database.BeginTransactionAsync(cancellationToken);

        var binding = await GetByTokenHashAsync(tokenHash, cancellationToken);

        if (binding is null || binding.Channel != channel || binding.RecipientId != null || binding.ExpiresAt <= nowUtc)
        {
            return false;
        }

        if (binding.AccountId is { } accountId)
        {
            // Тот же получатель сериализован с подтверждением, которое может создать аккаунт.
            await Context.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(hashtextextended({recipientId}, 0))", cancellationToken);
            await Context.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(hashtextextended({accountId.ToString()}, 1))", cancellationToken);

            var linkedToAnotherOwner = await CurrentAccountBindings().AnyAsync(x =>
                (x.AccountId == accountId && x.RecipientId != recipientId)
                || (x.AccountId != accountId && x.RecipientId == recipientId), cancellationToken);

            if (linkedToAnotherOwner)
            {
                return false;
            }
        }

        var changed = await Set.Where(x => x.TokenHash == tokenHash && x.Channel == channel
                && x.RecipientId == null && x.ExpiresAt > nowUtc
                && (x.OrderId == null || Context.RepairOrders.Any(order => order.Id == x.OrderId
                    && order.Status == RepairStatus.PendingContact)))
            .ExecuteUpdateAsync(update => update.SetProperty(x => x.RecipientId, recipientId)
                .SetProperty(x => x.LinkedAt, nowUtc), cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        return changed == 1;
    }
}
