using System.IdentityModel.Tokens.Jwt;
using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.IdentityModel.Tokens;
using ProPhoneService.Application.Contracts;
using ProPhoneService.Domain.Model;
using ProPhoneService.Domain.Repositories;
using ProPhoneService.Domain.Shared;
using ProPhoneService.Domain.Shared.Enum;

namespace ProPhoneService.Application.Services;

/// <summary>
/// Вход и подтверждение заявки кодом, доставленным привязанному пользователю VK
/// </summary>
public class AuthService(
    IAccountRepository accountRepository,
    IClientRepository clientRepository,
    IAuthCodeRepository authCodeRepository,
    IRepairOrderRepository orderRepository,
    INotifier notifier,
    TimeProvider timeProvider,
    AuthOptions authOptions,
    JwtOptions jwtOptions,
    IRefreshTokenStore refreshStore,
    IMessengerBindingRepository bindings,
    StatusNotificationService statusNotifications)
{
    /// <summary>
    /// Запросить код через подтверждённую привязку VK с ограничением частоты
    /// </summary>
    public Task<AuthOutcome> RequestCodeAsync(string? phone, CancellationToken cancellationToken = default,
        Guid? orderId = null, string? vkUserId = null) =>
        ExecuteForBindingAsync(phone, orderId, vkUserId,
            binding => RequestCodeCoreAsync(binding, cancellationToken), cancellationToken);

    private async Task<AuthOutcome> RequestCodeCoreAsync(MessengerBinding binding, CancellationToken ct)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;

        if (binding.OrderId is { } pendingId)
        {
            var order = await orderRepository.GetByIdAsync(pendingId, ct);

            if (order is null || order.Status != RepairStatus.PendingContact || order.CreatedAt.AddMinutes(ConfirmationRules.LifetimeMinutes) <= now)
            {
                return AuthOutcome.Failure(400, "Срок подтверждения истёк", "Оформите новую заявку");
            }
        }

        var authCode = await authCodeRepository.GetByBindingIdAsync(binding.Id, ct);

        if (authCode?.LockedUntil > now)
        {
            return AuthOutcome.Failure(429, "Контакт заблокирован", "Повторите попытку после окончания блокировки");
        }

        if (authCode is not null && authCode.CreatedAt > now.AddSeconds(-authOptions.RequestCodeCooldownSeconds))
        {
            return AuthOutcome.Failure(429, "Код уже отправлен", "Повторный запрос кода возможен позже");
        }

        var code = GenerateCode();
        await notifier.SendAsync(MessengerChannel.Vk, binding.RecipientId!,
            NotificationMessages.ConfirmationCode(code), ct);

        if (authCode is null)
        {
            authCode = new AuthCode { Id = Guid.NewGuid(), Phone = binding.Phone, BindingId = binding.Id, Code = code };
            await authCodeRepository.AddAsync(authCode, ct);
        }
        else
        {
            authCodeRepository.Update(authCode);
        }

        authCode.Code = code;
        authCode.ExpiresAt = now.AddMinutes(ConfirmationRules.LifetimeMinutes);
        authCode.CreatedAt = now;
        authCode.FailedAttempts = 0;
        authCode.LockedUntil = null;
        await authCodeRepository.SaveChangesAsync(ct);

        return AuthOutcome.SuccessNoContent();
    }

    /// <summary>
    /// Погасить код, активировать связанную заявку и выдать сессию аккаунта
    /// </summary>
    public async Task<AuthOutcome> ConfirmAsync(string? phone, string? code, CancellationToken cancellationToken = default,
        Guid? orderId = null, string? vkUserId = null, bool replaceRecoveryCode = false)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return AuthOutcome.Failure(400, "Код не введён", "Введите код из сообщения VK");
        }

        var outcome = await ExecuteForBindingAsync(phone, orderId, vkUserId,
            binding => ConfirmCoreAsync(binding, code.Trim(), replaceRecoveryCode && orderId is null, cancellationToken), cancellationToken);

        // Транзакция с заявкой, аккаунтом и погашенным кодом уже зафиксирована.
        if (outcome.ActivatedOrder is not null)
        {
            await statusNotifications.NotifyStatusChangedAsync(outcome.ActivatedOrder, cancellationToken);
        }

        return outcome;
    }

    private async Task<AuthOutcome> ExecuteForBindingAsync(string? phone, Guid? orderId, string? vkUserId,
        Func<MessengerBinding, Task<AuthOutcome>> operation, CancellationToken ct)
    {
        var selectors = (phone is null ? 0 : 1) + (orderId.HasValue ? 1 : 0) + (vkUserId is null ? 0 : 1);
        if (selectors != 1 || orderId == Guid.Empty)
        {
            return AuthOutcome.Failure(400, "Некорректный запрос", "Укажите заявку, VK ID или телефон существующего аккаунта");
        }

        if (phone is not null)
        {
            if (!PhoneNormalizer.TryNormalize(phone, out var normalized))
            {
                return InvalidPhone();
            }

            phone = normalized;
        }

        if (vkUserId is not null)
        {
            if (!long.TryParse(vkUserId, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0)
            {
                return AuthOutcome.Failure(400, "Некорректный VK ID", "Укажите числовой ID профиля VK");
            }

            vkUserId = id.ToString(CultureInfo.InvariantCulture);
        }

        async Task<MessengerBinding?> FindBindingAsync()
        {
            if (orderId is { } pendingId)
            {
                return await bindings.GetByOrderAsync(pendingId, ct);
            }

            if (vkUserId is { } recipientId)
            {
                var matches = await bindings.GetByRecipientAsync(recipientId, ct);
                return matches.Count == 1 ? matches[0] : null;
            }

            return await bindings.GetByPhoneAsync(phone!, ct);
        }

        var binding = await FindBindingAsync();
        if (binding is not { Channel: MessengerChannel.Vk, RecipientId: { } recipient, LinkedAt: not null }
            || (orderId.HasValue ? binding.OrderId != orderId : binding.AccountId is null))
        {
            return MissingBinding();
        }

        return await authCodeRepository.ExecuteForRecipientAsync(recipient, async () =>
        {
            // После ожидания блокировки заявка уже могла быть подтверждена, а привязка измениться.
            var current = await FindBindingAsync();
            return current is not null && current.Id == binding.Id && current.RecipientId == recipient
                ? await operation(current)
                : MissingBinding();
        }, ct);
    }

    private static AuthOutcome MissingBinding() =>
        AuthOutcome.Failure(400, "VK не привязан", "Проверьте данные или откройте VK по ссылке из заявки");

    private async Task<AuthOutcome> ConfirmCoreAsync(MessengerBinding binding, string code, bool replaceRecoveryCode, CancellationToken ct)
    {
        var authCode = await authCodeRepository.GetByBindingIdAsync(binding.Id, ct);
        var now = timeProvider.GetUtcNow().UtcDateTime;

        if (authCode is null)
        {
            return AuthOutcome.Failure(400, "Код не запрошен", "Сначала запросите код подтверждения");
        }

        if (authCode.LockedUntil > now)
        {
            return AuthOutcome.Failure(429, "Контакт заблокирован", "Повторите попытку после окончания блокировки");
        }

        if (authCode.ExpiresAt <= now)
        {
            return AuthOutcome.Failure(400, "Код истёк", "Запросите новый код подтверждения");
        }

        if (authCode.Code != code)
        {
            authCode.FailedAttempts++;
            var blocked = authCode.FailedAttempts >= authOptions.MaxFailedCodeAttempts;
            if (blocked)
            {
                authCode.LockedUntil = now.AddMinutes(authOptions.LockoutMinutes);
            }

            authCodeRepository.Update(authCode);
            await authCodeRepository.SaveChangesAsync(ct);

            return AuthOutcome.Failure(blocked ? 429 : 400, blocked ? "Контакт заблокирован" : "Неверный код",
                "Проверьте код из сообщения VK");
        }

        RepairOrder? pending = null;
        if (binding.OrderId is { } orderId)
        {
            pending = await orderRepository.GetWithDetailsAsync(orderId, ct);

            if (pending is null || pending.ContactPhone != binding.Phone || pending.Status != RepairStatus.PendingContact
                || pending.CreatedAt.AddMinutes(ConfirmationRules.LifetimeMinutes) <= now)
            {
                return AuthOutcome.Failure(400, "Срок подтверждения истёк", "Оформите новую заявку");
            }
        }

        var accountId = binding.AccountId;
        if (pending is not null)
        {
            var matches = await bindings.GetByRecipientAsync(binding.RecipientId!, ct);
            if (matches.Count > 1)
            {
                return AuthOutcome.Failure(409, "VK привязан к нескольким аккаунтам", "Обратитесь в мастерскую");
            }

            accountId = matches.SingleOrDefault()?.AccountId;
        }

        Account? account = null;
        Client? client = null;
        if (accountId is { } boundAccountId)
        {
            account = await accountRepository.GetByIdAsync(boundAccountId, ct);
            client = account is null ? null : await clientRepository.GetByIdAsync(account.ClientId, ct);

            if (account is null || client is null)
            {
                return AuthOutcome.Failure(403, "Нет доступа", "Привязка не соответствует аккаунту");
            }
        }
        else if (pending is null)
        {
            return MissingBinding();
        }

        if (account?.Role == AccountRole.Master
            && (authOptions.MasterVkUserId <= 0 || binding.RecipientId != authOptions.MasterVkUserId.ToString(CultureInfo.InvariantCulture)))
        {
            return AuthOutcome.Failure(403, "Нет доступа", "Для мастера требуется настроенная привязка VK");
        }

        MessengerBinding? accountBinding = null;
        if (account is null)
        {
            accountBinding = await bindings.GetByIdAsync(binding.Id, ct);
            if (accountBinding is null)
            {
                return MissingBinding();
            }
        }

        if (client is null)
        {
            await clientRepository.LockPhoneAsync(binding.Phone, ct);
            var existingClient = await clientRepository.GetByPhoneAsync(binding.Phone, ct);

            client = new Client
            {
                Id = Guid.NewGuid(),
                Name = pending?.ContactName ?? binding.Phone,
                Phone = existingClient is null ? binding.Phone : null,
            };

            await clientRepository.AddAsync(client, ct);
        }
        else if (string.IsNullOrWhiteSpace(client.Name) && !string.IsNullOrWhiteSpace(pending?.ContactName))
        {
            client.Name = pending.ContactName;
        }

        if (accountBinding is not null)
        {
            account = new Account { Id = Guid.NewGuid(), ClientId = client.Id };
            await accountRepository.AddAsync(account, ct);
            accountBinding.OrderId = null;
            accountBinding.AccountId = account.Id;
        }

        if (pending is not null)
        {
            pending.ConfirmClient(client.Id);
        }

        string? recoveryCode = null;
        if (account!.Role == AccountRole.Client && (account.RecoveryCodeHash is null || replaceRecoveryCode))
        {
            recoveryCode = RecoveryCode.Issue(account);
        }

        authCodeRepository.Remove(authCode);
        await clientRepository.SaveChangesAsync(ct);

        return AuthOutcome.Success(IssueTokens(account, now), pending) with { RecoveryCode = recoveryCode };
    }

    private static AuthOutcome InvalidPhone() =>
        AuthOutcome.Failure(400, "Некорректный телефон", "Укажите телефон в формате +7XXXXXXXXXX");

    /// <summary>
    /// Ротация сессии: погасить старый refresh-токен и выдать новую пару токенов
    /// </summary>
    /// <returns>Новая сессия или <c>null</c>-сбой, если refresh-токен не найден, уже погашен или истёк</returns>
    public async Task<AuthOutcome> Refresh(string? refreshToken, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(refreshToken))
        {
            return AuthOutcome.Failure(401, "Refresh-токен отсутствует", "Войдите заново");
        }

        var session = refreshStore.TryConsume(refreshToken);
        if (session is null)
        {
            return AuthOutcome.Failure(401, "Недействительный refresh-токен", "Войдите заново");
        }

        var account = await accountRepository.GetByIdAsync(session.AccountId, cancellationToken);
        var nowUtc = timeProvider.GetUtcNow().UtcDateTime;

        return account is null || account.SessionVersion != session.SessionVersion
            ? AuthOutcome.Failure(401, "Недействительный refresh-токен", "Войдите заново")
            : AuthOutcome.Success(IssueTokens(account, nowUtc));
    }

    private (string AccessToken, DateTime ExpiresAtUtc) IssueAccessToken(
        Account account,
        DateTime nowUtc)
    {
        var expiresAt = nowUtc.AddMinutes(authOptions.AccessTokenLifetimeMinutes);
        var securityKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtOptions.Key!));
        var credentials = new SigningCredentials(
            securityKey, SecurityAlgorithms.HmacSha256);

        var token = new JwtSecurityToken(
            issuer: jwtOptions.Issuer,
            audience: jwtOptions.Audience,
            claims:
            [
                new Claim(AuthClaims.Subject, account.Id.ToString()),
                new Claim(AuthClaims.ClientId, account.ClientId.ToString()),
                new Claim(AuthClaims.Role, account.Role.ToString()),
                new Claim(AuthClaims.SessionVersion, account.SessionVersion.ToString(CultureInfo.InvariantCulture)),
            ],
            expires: expiresAt,
            signingCredentials: credentials);

        return (new JwtSecurityTokenHandler().WriteToken(token), expiresAt);
    }

    private AuthTokens IssueTokens(Account account, DateTime nowUtc)
    {
        var (accessToken, expiresAt) = IssueAccessToken(account, nowUtc);
        var refreshToken = refreshStore.Issue(account.Id,
            timeProvider.GetUtcNow().AddDays(authOptions.RefreshTokenLifetimeDays), account.SessionVersion);

        return new AuthTokens(account.Id, account.ClientId, account.Role, accessToken, expiresAt, refreshToken);
    }

    private static string GenerateCode()
    {
        return RandomNumberGenerator.GetInt32(1_000_000).ToString("D6", CultureInfo.InvariantCulture);
    }

}
