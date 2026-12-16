using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using ProPhoneService.Application.Contracts;
using ProPhoneService.Domain.Model;
using ProPhoneService.Domain.Repositories;
using ProPhoneService.Domain.Shared;
using ProPhoneService.Domain.Shared.Enum;

namespace ProPhoneService.Infrastructure.EfCore;

/// <summary>
/// Восстановление доступа к кабинету через резервный код и новый профиль VK
/// </summary>
public class VkAccountRecoveryService(ProPhoneServiceDbContext db, IMessengerBindingRepository bindings,
    INotifier notifier, AuthOptions options, TimeProvider clock, ILogger<VkAccountRecoveryService> logger)
{
    private static readonly TimeSpan _lifetime = TimeSpan.FromMinutes(ConfirmationRules.LifetimeMinutes);

    /// <summary>
    /// Отправить код восстановления в новый профиль VK
    /// </summary>
    public async Task<RecoveryResult> RequestAsync(string recoveryCode, string vkUserId, CancellationToken ct)
    {
        var secret = RecoveryCode.Parse(recoveryCode);
        var recipient = ParseRecipient(vkUserId);

        if (secret is null || recipient is null)
        {
            return RecoveryResult.Invalid;
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var account = await LockAccountAsync(SHA256.HashData(secret), ct);

        if (account is null)
        {
            return RecoveryResult.Invalid;
        }

        var now = clock.GetUtcNow().UtcDateTime;

        if (account.RecoveryExpiresAt is { } expires && expires > now
            && (account.RecoveryAttempts >= options.MaxFailedCodeAttempts
                || expires - _lifetime > now.AddSeconds(-options.RequestCodeCooldownSeconds)))
        {
            return RecoveryResult.Wait;
        }

        if ((await bindings.GetByRecipientAsync(recipient, ct)).Count != 0)
        {
            return RecoveryResult.RecipientUnavailable;
        }

        var otp = RandomNumberGenerator.GetInt32(1_000_000).ToString("D6", CultureInfo.InvariantCulture);
        await notifier.SendAsync(MessengerChannel.Vk, recipient,
            $"Код для восстановления кабинета на этот VK: {otp}. Введите его на сайте мастерской.", ct);

        account.RecoveryConfirmationHash = ConfirmationHash(secret, recipient, otp);
        account.RecoveryAttempts = 0;
        account.RecoveryExpiresAt = clock.GetUtcNow().UtcDateTime.Add(_lifetime);

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return RecoveryResult.Success;
    }

    /// <summary>
    /// Подтвердить замену профиля VK и завершить прежние сессии
    /// </summary>
    public async Task<RecoveryResult> ConfirmAsync(string recoveryCode, string vkUserId, string code, CancellationToken ct)
    {
        var secret = RecoveryCode.Parse(recoveryCode);
        var recipient = ParseRecipient(vkUserId);

        if (secret is null || recipient is null || code.Length != 6 || !code.All(char.IsAsciiDigit))
        {
            return RecoveryResult.Invalid;
        }

        var hash = SHA256.HashData(secret);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var owner = await db.Set<Account>().Where(a => a.Role == AccountRole.Client && a.RecoveryCodeHash == hash)
            .Select(a => new { a.Id, a.ClientId }).SingleOrDefaultAsync(ct);

        if (owner is null)
        {
            return RecoveryResult.Invalid;
        }

        var previous = await bindings.GetByClientIdAsync(owner.ClientId, ct);

        if (previous?.RecipientId is not { } oldRecipient || oldRecipient == recipient)
        {
            return RecoveryResult.Invalid;
        }

        await LockBindingsAsync(oldRecipient, recipient, owner.Id, ct);

        var account = await LockAccountAsync(hash, ct);

        if (account?.RecoveryConfirmationHash is not { } expected
            || account.RecoveryExpiresAt is not { } expires || expires <= clock.GetUtcNow().UtcDateTime
            || (await bindings.GetByClientIdAsync(owner.ClientId, ct))?.Id != previous.Id)
        {
            return RecoveryResult.Invalid;
        }

        if (account.RecoveryAttempts >= options.MaxFailedCodeAttempts)
        {
            return RecoveryResult.Wait;
        }

        if (!CryptographicOperations.FixedTimeEquals(expected, ConfirmationHash(secret, recipient, code)))
        {
            account.RecoveryAttempts++;
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return account.RecoveryAttempts >= options.MaxFailedCodeAttempts ? RecoveryResult.Wait : RecoveryResult.Invalid;
        }

        if ((await bindings.GetByRecipientAsync(recipient, ct)).Count != 0)
        {
            return RecoveryResult.RecipientUnavailable;
        }

        await ReplaceBindingAsync(account.Id, previous.Phone, recipient, ct);

        account.SessionVersion++;
        account.RecoveryCodeHash = null;
        account.RecoveryConfirmationHash = null;
        account.RecoveryExpiresAt = null;
        account.RecoveryAttempts = 0;

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        logger.LogInformation("Клиент восстановил доступ через VK для аккаунта {AccountId}", account.Id);

        return RecoveryResult.Success;
    }

    private async Task LockBindingsAsync(string oldRecipient, string recipient, Guid accountId, CancellationToken ct)
    {
        foreach (var id in new[] { oldRecipient, recipient }.Order(StringComparer.Ordinal))
        {
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(hashtextextended({id}, 0))", ct);
        }

        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({accountId.ToString()}, 1))", ct);
    }

    private async Task ReplaceBindingAsync(Guid accountId, string phone, string recipient, CancellationToken ct)
    {
        await db.Set<MessengerBinding>().Where(b => b.AccountId == accountId && b.Channel == MessengerChannel.Vk)
            .ExecuteDeleteAsync(ct);

        var now = clock.GetUtcNow().UtcDateTime;
        db.Add(new MessengerBinding
        {
            Id = Guid.NewGuid(),
            AccountId = accountId,
            Channel = MessengerChannel.Vk,
            TokenHash = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)),
            Phone = phone,
            RecipientId = recipient,
            LinkedAt = now,
            ExpiresAt = now,
        });
    }

    private async Task<Account?> LockAccountAsync(byte[] hash, CancellationToken ct)
    {
        var rows = await db.Set<Account>().FromSqlInterpolated(
            $"SELECT * FROM account WHERE recovery_code_hash = {hash} FOR UPDATE").ToListAsync(ct);
        var account = rows.SingleOrDefault();
        return account?.Role == AccountRole.Client ? account : null;
    }

    private string? ParseRecipient(string value) =>
        long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
        && id > 0 && id != options.MasterVkUserId ? id.ToString(CultureInfo.InvariantCulture) : null;

    private static byte[] ConfirmationHash(byte[] secret, string recipient, string code) =>
        HMACSHA256.HashData(secret, Encoding.ASCII.GetBytes($"{recipient}:{code}"));
}
