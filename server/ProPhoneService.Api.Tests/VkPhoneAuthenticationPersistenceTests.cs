using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Moq;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MapsterMapper;
using ProPhoneService.Application.Contracts;
using ProPhoneService.Application.Services;
using ProPhoneService.Domain.Model;
using ProPhoneService.Domain.Shared;
using ProPhoneService.Domain.Shared.Enum;
using ProPhoneService.Infrastructure.EfCore;
using ProPhoneService.Infrastructure.EfCore.Repositories;
using static ProPhoneService.Api.Tests.MessengerBindingPersistenceTests;

namespace ProPhoneService.Api.Tests;

public class VkPhoneAuthenticationPersistenceTests
{
    private const string Phone = "+79001234567";

    private class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = TimeProvider.System.GetUtcNow();

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Flow(ProPhoneServiceDbContext db, Clock clock)
    {
        public List<string> Messages { get; } = [];
        public bool FailDelivery { get; set; }
        public Func<string, Task>? BeforeSend { get; set; }

        public MessengerBindingService Bindings => new(new MessengerBindingRepository(db),
            new RepairOrderRepository(db), new AccountRepository(db), new ClientRepository(db),
            MessengerDeliveryTests.Options(), clock);

        public AuthService Auth => new(new AccountRepository(db), new ClientRepository(db), new AuthCodeRepository(db),
            new RepairOrderRepository(db), Notifier(), clock, new AuthOptions(), new JwtOptions
            {
                Key = new string('x', 48), Issuer = "tests", Audience = "tests",
            }, new InMemoryRefreshTokenStore(clock), new MessengerBindingRepository(db), Notifications);

        public StatusNotificationService Notifications => new(clock, Notifier(), new EfRepository<NotificationLog>(db),
            new NotificationOptions { RetryDelay = TimeSpan.Zero }, NullLogger<StatusNotificationService>.Instance,
            new MessengerBindingRepository(db));

        public INotifier Notifier()
        {
            var notifier = new Mock<INotifier>();
            notifier.Setup(x => x.SendAsync(MessengerChannel.Vk, It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Returns(async (MessengerChannel _, string _, string text, CancellationToken _) =>
                {
                    if (FailDelivery) throw new MessengerUnavailableException(MessengerChannel.Vk);
                    if (BeforeSend is not null)
                    {
                        await BeforeSend(text);
                    }

                    Messages.Add(text);
                });
            return notifier.Object;
        }

        public async Task<(RepairOrder Order, string Token)> PendingAsync(string name = "Иван", string phone = Phone)
        {
            var device = new Device { Id = Guid.NewGuid(), Manufacturer = "Test", Model = "Test", Type = DeviceType.Phone };
            var order = RepairOrder.CreatePending(device.Id, phone);
            order.ContactName = name;
            order.CreatedAt = clock.GetUtcNow().UtcDateTime;
            db.AddRange(device, order);
            await db.SaveChangesAsync();
            var link = await Bindings.CreateForOrderAsync(order.Id, MessengerChannel.Vk);
            return (order, link!.Url.Split("ref=")[1]);
        }

        public async Task Callback(string token, long recipient = 42)
        {
            // Callback приходит в новом scope после HTTP-запроса создания заявки
            db.ChangeTracker.Clear();
            var handler = new VkUpdateHandler(Bindings, Notifier(), MessengerDeliveryTests.Options(), Auth);
            using var json = JsonDocument.Parse(JsonSerializer.Serialize(new
            {
                type = "message_new", group_id = 123,
                @object = new { message = new { from_id = recipient, peer_id = recipient, @ref = token } },
            }));
            await handler.HandleAsync(json.RootElement);
        }
    }

    [PostgresFact]
    public async Task VkCallback_CodeConfirmationAndRepeatLogin_KeepSameAccountAndBinding()
    {
        await using var database = await Database.CreateAsync();
        await using var db = database.Context();
        var clock = new Clock();
        var flow = new Flow(db, clock);
        var (order, token) = await flow.PendingAsync();

        await flow.Callback(token);
        var code = await db.Set<AuthCode>().SingleAsync();
        var first = await flow.Auth.ConfirmAsync(null, code.Code, orderId: order.Id);
        var replay = await flow.Auth.ConfirmAsync(null, code.Code, orderId: order.Id);
        await flow.Auth.RequestCodeAsync(null, vkUserId: "42");
        var nextCode = await db.Set<AuthCode>().SingleAsync();
        var second = await flow.Auth.ConfirmAsync(null, nextCode.Code, vkUserId: "42");

        Assert.Equal(200, first.StatusCode);
        Assert.Equal(400, replay.StatusCode);
        Assert.NotNull(first.RecoveryCode);
        Assert.Null(second.RecoveryCode);
        Assert.Equal(first.Tokens!.AccountId, second.Tokens!.AccountId);
        Assert.Equal(RepairStatus.Created, (await db.Set<RepairOrder>().SingleAsync(x => x.Id == order.Id)).Status);
        Assert.Equal(first.Tokens.ClientId, (await db.Set<RepairOrder>().SingleAsync(x => x.Id == order.Id)).ClientId);
        Assert.Single(await db.Set<Client>().ToListAsync());
        Assert.Single(await db.Set<Account>().ToListAsync());
        var binding = await db.Set<MessengerBinding>().SingleAsync();
        Assert.Null(binding.OrderId);
        Assert.Equal(first.Tokens.AccountId, binding.AccountId);
        Assert.Contains(flow.Messages, message => message.Contains("Мессенджер успешно привязан!"));
        Assert.Contains(flow.Messages, message => Regex.IsMatch(message, @"Ваш код подтверждения: \d{6}"));
        Assert.Single(flow.Messages, message => message.StartsWith("Заявка принята"));
        var notification = await db.NotificationLogs.SingleAsync();
        Assert.Equal(MessengerChannel.Vk, notification.Channel);
        Assert.Equal("42", notification.Recipient);
        Assert.Equal(NotificationDeliveryStatus.Sent, notification.Status);
        Assert.Equal(1, notification.Attempts);
    }

    [PostgresFact]
    public async Task RecoveryEndpoints_ConfirmNewVkAndRejectPriorBearerAndCookie()
    {
        await using var database = await Database.CreateAsync();
        await using var db = database.Context();
        var flow = new Flow(db, new Clock());
        var (order, token) = await flow.PendingAsync();
        await flow.Callback(token);
        using var factory = ProgramStartupTests.Factory("Development", host =>
        {
            host.UseSetting("ConnectionStrings:Default", db.Database.GetConnectionString());
            host.ConfigureTestServices(services =>
            {
                services.AddSingleton(flow.Notifier());
                services.AddHttpClient("VkNotifier").ConfigurePrimaryHttpMessageHandler(
                    () => new MessengerDeliveryTests.Handler("""{"response":[{"id":77}]}"""));
            });
        });
        using var http = factory.CreateClient();
        var response = await http.PostAsJsonAsync("/api/auth/confirm", new
        {
            orderId = order.Id, code = (await db.Set<AuthCode>().SingleAsync()).Code,
        });
        response.EnsureSuccessStatusCode();
        var login = (await response.Content.ReadFromJsonAsync<JsonElement>());
        var recoveryCode = login.GetProperty("recoveryCode").GetString();
        http.WithToken(login.GetProperty("accessToken").GetString()!);
        var request = new { recoveryCode, vkUserId = "https://vk.com/username" };
        Assert.Equal(HttpStatusCode.NoContent, (await http.PostAsJsonAsync("/api/auth/recovery/request", request)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/api/me")).StatusCode);
        var confirmation = new { recoveryCode, request.vkUserId, code = Regex.Match(flow.Messages.Last(), @"\b[0-9]{6}\b").Value };
        Assert.Equal(HttpStatusCode.NoContent, (await http.PostAsJsonAsync("/api/auth/recovery/confirm", confirmation)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/api/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsync("/api/auth/refresh", null)).StatusCode);

        http.DefaultRequestHeaders.Authorization = null;
        var target = new { vkUserId = "@username" };
        var sent = await http.PostAsJsonAsync("/api/auth/request-code", target);
        Assert.Equal(HttpStatusCode.NoContent, sent.StatusCode);

        var signIn = new { vkUserId = "vk.ru/username", code = Regex.Match(flow.Messages.Last(), @"\b[0-9]{6}\b").Value };
        var restored = await http.PostAsJsonAsync("/api/auth/confirm", signIn);
        restored.EnsureSuccessStatusCode();
        var session = await restored.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(login.GetProperty("accountId").GetGuid(), session.GetProperty("accountId").GetGuid());
    }

    [PostgresFact]
    public async Task Recovery_RequiresBothCodesAndNewRecipient_RevokesOldSessionAndPreservesOrder()
    {
        await using var database = await Database.CreateAsync();
        await using var db = database.Context();
        var clock = new Clock();
        var flow = new Flow(db, clock);
        var (order, token) = await flow.PendingAsync();
        await flow.Callback(token);
        var auth = flow.Auth;
        var login = await auth.ConfirmAsync(null, (await db.Set<AuthCode>().SingleAsync()).Code, orderId: order.Id);
        var backup = Assert.IsType<string>(login.RecoveryCode);
        var recovery = new VkAccountRecoveryService(db, new MessengerBindingRepository(db), flow.Notifier(),
            new AuthOptions(), clock, NullLogger<VkAccountRecoveryService>.Instance);
        Assert.Equal(RecoveryResult.Success, await recovery.RequestAsync(backup, "77", default));
        var otp = Regex.Match(flow.Messages.Last(), @"\b[0-9]{6}\b").Value;
        Assert.Equal(RecoveryResult.Invalid, await recovery.ConfirmAsync(backup, "78", otp, default));
        Assert.Equal("42", (await db.Set<MessengerBinding>().SingleAsync()).RecipientId);
        clock.Now = clock.Now.AddHours(1);
        Assert.Equal(RecoveryResult.Invalid, await recovery.ConfirmAsync(backup, "77", otp, default));
        Assert.Equal(RecoveryResult.Success, await recovery.RequestAsync(backup, "77", default));
        otp = Regex.Match(flow.Messages.Last(), @"\b[0-9]{6}\b").Value;
        Assert.Equal(RecoveryResult.Success, await recovery.ConfirmAsync(backup, "77", otp, default));
        db.ChangeTracker.Clear();
        Assert.Equal(RecoveryResult.Invalid, await recovery.ConfirmAsync(backup, "77", otp, default));
        Assert.False(await new AccountRepository(db).IsSessionCurrentAsync(login.Tokens!.AccountId, 0, default));
        Assert.Equal(401, (await auth.Refresh(login.Tokens.RefreshToken)).StatusCode);
        Assert.Equal("77", (await db.Set<MessengerBinding>().SingleAsync()).RecipientId);
        await auth.RequestCodeAsync(null, vkUserId: "77");
        var restored = await auth.ConfirmAsync(null, (await db.Set<AuthCode>().SingleAsync()).Code, vkUserId: "77");
        Assert.Equal(login.Tokens.AccountId, restored.Tokens!.AccountId);
        Assert.Equal(restored.Tokens.ClientId, (await db.Set<RepairOrder>().SingleAsync()).ClientId);
        Assert.NotNull(restored.RecoveryCode);
        Assert.NotEqual(backup, restored.RecoveryCode);
    }

    [PostgresFact]
    public async Task Confirmation_ActivatesOnlyLinkedOrderAndPreservesExistingName()
    {
        await using var database = await Database.CreateAsync();
        await using var db = database.Context();
        var clock = new Clock();
        var flow = new Flow(db, clock);
        var (first, token) = await flow.PendingAsync("Первое имя");
        await flow.Callback(token);
        var code = await db.Set<AuthCode>().SingleAsync();
        var firstSession = await flow.Auth.ConfirmAsync(null, code.Code, orderId: first.Id);
        var (second, secondToken) = await flow.PendingAsync("Другое имя", "+79000000000");
        var (unbound, _) = await flow.PendingAsync("Без привязки");

        await flow.Callback(secondToken);
        var secondCode = await db.Set<AuthCode>().SingleAsync();
        var result = await flow.Auth.ConfirmAsync(null, secondCode.Code, orderId: second.Id);

        Assert.Equal(200, result.StatusCode);
        Assert.Equal(firstSession.Tokens!.AccountId, result.Tokens!.AccountId);
        Assert.Equal(RepairStatus.Created, (await db.Set<RepairOrder>().SingleAsync(x => x.Id == first.Id)).Status);
        Assert.Equal(RepairStatus.Created, (await db.Set<RepairOrder>().SingleAsync(x => x.Id == second.Id)).Status);
        Assert.Equal(RepairStatus.PendingContact, unbound.Status);
        Assert.Equal("Первое имя", (await db.Set<Client>().SingleAsync()).Name);
    }

    [PostgresFact]
    public async Task SameContactPhone_DifferentVkAccountsKeepSeparateOrdersAndCodes()
    {
        await using var database = await Database.CreateAsync();
        await using var db = database.Context();
        var clock = new Clock();
        var flow = new Flow(db, clock);
        var existingClient = new Client { Id = Guid.NewGuid(), Name = "Существующий клиент", Phone = Phone };
        var existingAccount = new Account { Id = Guid.NewGuid(), ClientId = existingClient.Id };
        db.AddRange(existingClient, existingAccount, new MessengerBinding
        {
            Id = Guid.NewGuid(), TokenHash = "existing", Phone = Phone, Channel = MessengerChannel.Vk,
            AccountId = existingAccount.Id, RecipientId = "77", LinkedAt = clock.Now.UtcDateTime,
        });
        await db.SaveChangesAsync();

        var (first, firstToken) = await flow.PendingAsync();
        var (second, secondToken) = await flow.PendingAsync();
        await flow.Callback(firstToken, 42);
        await flow.Callback(secondToken, 99);
        var firstCode = await (from code in db.Set<AuthCode>()
            join binding in db.Set<MessengerBinding>() on code.BindingId equals binding.Id
            where binding.OrderId == first.Id
            select code.Code).SingleAsync();
        var secondCode = await (from code in db.Set<AuthCode>()
            join binding in db.Set<MessengerBinding>() on code.BindingId equals binding.Id
            where binding.OrderId == second.Id
            select code.Code).SingleAsync();

        var firstResult = await flow.Auth.ConfirmAsync(null, firstCode, orderId: first.Id);
        var secondResult = await flow.Auth.ConfirmAsync(null, secondCode, orderId: second.Id);

        var firstSession = Assert.IsType<AuthTokens>(firstResult.Tokens);
        var secondSession = Assert.IsType<AuthTokens>(secondResult.Tokens);
        Assert.NotEqual(firstSession.AccountId, secondSession.AccountId);
        Assert.DoesNotContain(existingAccount.Id, new[] { firstSession.AccountId, secondSession.AccountId });
        Assert.Equal(firstSession.ClientId, (await db.RepairOrders.FindAsync(first.Id))!.ClientId);
        Assert.Equal(secondSession.ClientId, (await db.RepairOrders.FindAsync(second.Id))!.ClientId);
        Assert.Equal(Phone, (await db.Set<Client>().FindAsync(existingClient.Id))!.Phone);
        Assert.All(await db.Set<Client>().Where(x => x.Id != existingClient.Id).ToListAsync(), x => Assert.Null(x.Phone));
        Assert.Equal("42", (await db.NotificationLogs.SingleAsync(x => x.RepairOrderId == first.Id)).Recipient);
        Assert.Equal("99", (await db.NotificationLogs.SingleAsync(x => x.RepairOrderId == second.Id)).Recipient);
        Assert.Equal(204, (await flow.Auth.RequestCodeAsync(Phone)).StatusCode);
        var loginCode = await db.Set<AuthCode>().SingleAsync();
        Assert.Equal(existingAccount.Id, (await flow.Auth.ConfirmAsync(Phone, loginCode.Code)).Tokens!.AccountId);
    }

    [PostgresFact]
    public async Task Expiration_CancelsOnlyPendingOrdersWithHistoryAndNoNotification()
    {
        await using var database = await Database.CreateAsync();
        await using var db = database.Context();
        var clock = new Clock();
        var flow = new Flow(db, clock);
        var (expired, token) = await flow.PendingAsync();
        await flow.Callback(token);
        var code = await db.Set<AuthCode>().SingleAsync();
        clock.Now = clock.Now.AddMinutes(ConfirmationRules.LifetimeMinutes);
        var (fresh, _) = await flow.PendingAsync();
        var messagesBefore = flow.Messages.Count;
        var orders = new RepairOrderRepository(db);

        var confirmed = await flow.Auth.ConfirmAsync(null, code.Code, orderId: expired.Id);
        var cancelled = await orders.CancelExpiredPendingAsync(clock.Now.UtcDateTime);
        var again = await orders.CancelExpiredPendingAsync(clock.Now.UtcDateTime);
        db.ChangeTracker.Clear();

        Assert.Equal(400, confirmed.StatusCode);
        Assert.Equal(1, cancelled);
        Assert.Equal(0, again);
        Assert.Equal(RepairStatus.Cancelled, (await orders.GetByIdAsync(expired.Id))!.Status);
        Assert.Equal(RepairStatus.PendingContact, (await orders.GetByIdAsync(fresh.Id))!.Status);
        Assert.Single(await db.Set<RepairStatusHistory>().Where(x => x.RepairOrderId == expired.Id
            && x.Status == RepairStatus.Cancelled).ToListAsync());
        Assert.Equal(messagesBefore, flow.Messages.Count);
        await flow.Notifications.NotifyStatusChangedAsync((await orders.GetByIdAsync(expired.Id))!);
        Assert.Equal(messagesBefore, flow.Messages.Count);
        Assert.Empty(await db.NotificationLogs.ToListAsync());
    }

    [PostgresFact]
    public async Task LateCodeCannotActivateOrderEvenWhenCodeHasNotExpired()
    {
        await using var database = await Database.CreateAsync();
        await using var db = database.Context();
        var clock = new Clock();
        var flow = new Flow(db, clock);
        var (order, token) = await flow.PendingAsync();
        clock.Now = clock.Now.AddMinutes(4);
        await flow.Callback(token);
        var code = await db.Set<AuthCode>().SingleAsync();
        clock.Now = clock.Now.AddMinutes(1);

        var result = await flow.Auth.ConfirmAsync(null, code.Code, orderId: order.Id);

        Assert.True(code.ExpiresAt > clock.Now.UtcDateTime);
        Assert.Equal(400, result.StatusCode);
        Assert.Empty(await db.Set<Account>().ToListAsync());
    }

    [PostgresFact]
    public async Task DeliveryFailure_DoesNotStartCooldownAndCallbackCanBeRetried()
    {
        await using var database = await Database.CreateAsync();
        await using var db = database.Context();
        var flow = new Flow(db, new Clock());
        var (order, token) = await flow.PendingAsync();
        Assert.True(await flow.Bindings.BindAsync(MessengerChannel.Vk, token, 42));
        flow.FailDelivery = true;

        await Assert.ThrowsAsync<MessengerUnavailableException>(() => flow.Auth.RequestCodeAsync(null, orderId: order.Id));
        Assert.Empty(await db.Set<AuthCode>().ToListAsync());
        flow.FailDelivery = false;
        var retry = await flow.Auth.RequestCodeAsync(null, orderId: order.Id);
        var cooldown = await flow.Auth.RequestCodeAsync(null, orderId: order.Id);

        Assert.Equal(204, retry.StatusCode);
        Assert.Equal(429, cooldown.StatusCode);
        Assert.Single(await db.Set<AuthCode>().ToListAsync());
    }

    [PostgresFact]
    public async Task ConcurrentConfirmation_ConsumesCodeAndCreatesAccountOnlyOnce()
    {
        await using var database = await Database.CreateAsync();
        var clock = new Clock();
        string code;
        Guid orderId;
        await using (var db = database.Context())
        {
            var flow = new Flow(db, clock);
            var (order, token) = await flow.PendingAsync();
            orderId = order.Id;
            await flow.Callback(token);
            code = (await db.Set<AuthCode>().SingleAsync()).Code;
        }
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = Enumerable.Range(0, 4).Select(async _ =>
        {
            await using var db = database.Context();
            await start.Task;
            return await new Flow(db, clock).Auth.ConfirmAsync(null, code, orderId: orderId);
        }).ToArray();

        start.SetResult();
        var results = await Task.WhenAll(attempts);

        Assert.Single(results, x => x.StatusCode == 200);
        Assert.Equal(3, results.Count(x => x.StatusCode == 400));
        await using var check = database.Context();
        Assert.Single(await check.Set<Client>().ToListAsync());
        Assert.Single(await check.Set<Account>().ToListAsync());
        Assert.Empty(await check.Set<AuthCode>().ToListAsync());
    }

    [PostgresFact]
    public async Task ConcurrentFirstOrdersForSameVk_ReuseOneAccount()
    {
        await using var database = await Database.CreateAsync();
        var clock = new Clock();
        List<(Guid OrderId, string Code)> challenges = [];
        await using (var db = database.Context())
        {
            var flow = new Flow(db, clock);
            var (first, firstToken) = await flow.PendingAsync();
            var (second, secondToken) = await flow.PendingAsync(phone: "+79000000000");
            await flow.Callback(firstToken);
            await flow.Callback(secondToken);
            var savedCodes = await (from code in db.Set<AuthCode>()
                join binding in db.Set<MessengerBinding>() on code.BindingId equals binding.Id
                select new { OrderId = binding.OrderId!.Value, code.Code })
                .ToListAsync();
            challenges = savedCodes.Select(x => (x.OrderId, x.Code)).ToList();
            Assert.Equal(new[] { first.Id, second.Id }.Order(), challenges.Select(x => x.OrderId).Order());
        }

        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var confirmations = challenges.Select(async challenge =>
        {
            await using var db = database.Context();
            await start.Task;
            return await new Flow(db, clock).Auth.ConfirmAsync(null, challenge.Code, orderId: challenge.OrderId);
        }).ToArray();

        start.SetResult();
        var results = await Task.WhenAll(confirmations);

        Assert.All(results, result => Assert.Equal(200, result.StatusCode));
        Assert.Equal(results[0].Tokens!.AccountId, results[1].Tokens!.AccountId);
        await using var check = database.Context();
        Assert.Single(await check.Set<Account>().ToListAsync());
        Assert.Equal(2, await check.RepairOrders.CountAsync(x => x.Status == RepairStatus.Created));
    }

    [PostgresFact]
    public async Task MasterBootstrap_CreatesTrustedVkBindingAndDoesNotDuplicateIt()
    {
        await using var database = await Database.CreateAsync();
        await using var db = database.Context();
        var seeder = new MasterAccountSeeder(TimeProvider.System, new ClientRepository(db), new AccountRepository(db),
            new MessengerBindingRepository(db), new AuthOptions { MasterPhone = Phone, MasterVkUserId = 42 },
            NullLogger<MasterAccountSeeder>.Instance);

        var first = await seeder.EnsureAsync();
        var second = await seeder.EnsureAsync();

        Assert.True(first);
        Assert.False(second);
        Assert.Single(await db.Set<Client>().ToListAsync());
        var account = await db.Set<Account>().SingleAsync();
        Assert.Equal(AccountRole.Master, account.Role);
        var binding = await db.Set<MessengerBinding>().SingleAsync();
        Assert.Equal(account.Id, binding.AccountId);
        Assert.Equal("42", binding.RecipientId);
    }

    [PostgresFact]
    public async Task Registration_SavesAvailablePhoneAndAllowsRepeatLoginThroughVk()
    {
        await using var database = await Database.CreateAsync();
        await using var db = database.Context();
        var flow = new Flow(db, new Clock());
        var (order, token) = await flow.PendingAsync("Исходное имя");
        await flow.Callback(token);
        var firstCode = await db.Set<AuthCode>().SingleAsync();
        var first = await flow.Auth.ConfirmAsync(null, firstCode.Code, orderId: order.Id);
        var client = await db.Set<Client>().SingleAsync();
        db.ChangeTracker.Clear();
        var byPhone = await flow.Auth.RequestCodeAsync(Phone);
        Assert.Equal(204, byPhone.StatusCode);
        var nextCode = await db.Set<AuthCode>().SingleAsync();

        var result = await flow.Auth.ConfirmAsync(Phone, nextCode.Code);

        Assert.Equal(200, result.StatusCode);
        Assert.Equal(first.Tokens!.AccountId, result.Tokens!.AccountId);
        Assert.Equal(Phone, client.Phone);
        Assert.Equal(Phone, order.ContactPhone);
        Assert.Equal("Исходное имя", client.Name);
        Assert.Single(await db.Set<Client>().ToListAsync());
    }

    [PostgresFact]
    public async Task CreatedNotification_SeesCommittedOrderAccountAndConsumedCode()
    {
        await using var database = await Database.CreateAsync();
        await using var db = database.Context();
        var flow = new Flow(db, new Clock());
        var (order, token) = await flow.PendingAsync();
        await flow.Callback(token);
        var code = (await db.Set<AuthCode>().SingleAsync()).Code;
        var sawCommitted = false;
        flow.BeforeSend = async message =>
        {
            if (!message.StartsWith("Заявка принята")) return;
            await using var independent = database.Context();
            var saved = await independent.RepairOrders.SingleAsync(x => x.Id == order.Id);
            Assert.Equal(RepairStatus.Created, saved.Status);
            Assert.Single(await independent.Set<Account>().ToListAsync());
            Assert.Empty(await independent.Set<AuthCode>().ToListAsync());
            sawCommitted = true;
        };

        var result = await flow.Auth.ConfirmAsync(null, code, orderId: order.Id);

        Assert.Equal(200, result.StatusCode);
        Assert.True(sawCommitted);
        Assert.Equal(NotificationDeliveryStatus.Sent, (await db.NotificationLogs.SingleAsync()).Status);
    }

    [PostgresFact]
    public async Task CreatedDeliveryFailure_DoesNotRollbackActivationOrIssueAnotherNotificationOnReplay()
    {
        await using var database = await Database.CreateAsync();
        await using var db = database.Context();
        var flow = new Flow(db, new Clock());
        var (order, token) = await flow.PendingAsync();
        await flow.Callback(token);
        var code = (await db.Set<AuthCode>().SingleAsync()).Code;
        flow.FailDelivery = true;

        var result = await flow.Auth.ConfirmAsync(null, code, orderId: order.Id);
        var replay = await flow.Auth.ConfirmAsync(null, code, orderId: order.Id);

        Assert.Equal(200, result.StatusCode);
        Assert.NotNull(result.Tokens);
        Assert.Equal(400, replay.StatusCode);
        Assert.Equal(RepairStatus.Created, (await db.RepairOrders.SingleAsync(x => x.Id == order.Id)).Status);
        Assert.Empty(await db.Set<AuthCode>().ToListAsync());
        var log = await db.NotificationLogs.SingleAsync();
        Assert.Equal(NotificationDeliveryStatus.Failed, log.Status);
        Assert.Equal(MessengerChannel.Vk, log.Channel);
        Assert.Equal("42", log.Recipient);
        Assert.Equal(3, log.Attempts);
    }

    [PostgresFact]
    public async Task AuthenticatedCreate_NotifiesOwnerInsteadOfPhoneFromRequest()
    {
        await using var database = await Database.CreateAsync();
        await using var db = database.Context();
        var clock = new Clock { Now = new DateTimeOffset(2026, 11, 16, 8, 0, 0, TimeSpan.Zero) };
        var flow = new Flow(db, clock);
        var (order, token) = await flow.PendingAsync();
        await flow.Callback(token);
        var auth = await flow.Auth.ConfirmAsync(null, (await db.Set<AuthCode>().SingleAsync()).Code, orderId: order.Id);
        var stranger = new Client { Id = Guid.NewGuid(), Name = "Другой клиент", Phone = "+79000000000" };
        var strangerAccount = new Account { Id = Guid.NewGuid(), ClientId = stranger.Id };
        db.AddRange(stranger, strangerAccount, new MessengerBinding
        {
            Id = Guid.NewGuid(), TokenHash = "stranger", Phone = stranger.Phone, Channel = MessengerChannel.Vk,
            AccountId = strangerAccount.Id, RecipientId = "99", LinkedAt = clock.Now.UtcDateTime,
        });
        await db.SaveChangesAsync();
        flow.Messages.Clear();
        var creation = new OrderCreationService(new EfRepository<Device>(db), new ServiceRepository(db),
            new RepairOrderRepository(db), flow.Bindings, clock, Options.Create(new WorkshopOptions { WorkingDays = [1, 2, 3, 4, 5] }), flow.Notifications);

        var result = await creation.CreateAsync(new CreateOrderRequest
        {
            Name = "Иван", Phone = stranger.Phone, DeviceType = DeviceType.Phone,
            DeviceManufacturer = "Test", DeviceModel = "Test", PreferredVisitAt = clock.Now.AddHours(1),
        }, auth.Tokens!.ClientId);

        Assert.True(result.IsSuccess);
        Assert.False(result.RequiresContactConfirmation);
        var message = Assert.Single(flow.Messages);
        Assert.Contains("Заявка принята", message);
        Assert.Contains(result.OrderNumber!, message);
        var log = await db.NotificationLogs.SingleAsync(x => x.RepairOrderId == result.OrderId);
        Assert.Equal("42", log.Recipient);
        Assert.Equal(NotificationDeliveryStatus.Sent, log.Status);
    }

    [PostgresFact]
    public async Task Workflow_NotifiesProgressAndReady_ButDoesNotNotifyCompletion()
    {
        await using var database = await Database.CreateAsync();
        await using var db = database.Context();
        var flow = new Flow(db, new Clock());
        var (order, token) = await flow.PendingAsync();
        await flow.Callback(token);
        await flow.Auth.ConfirmAsync(null, (await db.Set<AuthCode>().SingleAsync()).Code, orderId: order.Id);
        flow.Messages.Clear();
        var workflow = new OrderWorkflowService(new RepairOrderRepository(db), flow.Notifications,
            Mock.Of<IMapper>(), NullLogger<OrderWorkflowService>.Instance);

        var progress = await workflow.ChangeStatusAsync(order.Id, RepairStatus.InProgress);
        var ready = await workflow.ChangeStatusAsync(order.Id, RepairStatus.Ready);
        var completed = await workflow.ChangeStatusAsync(order.Id, RepairStatus.Completed);

        Assert.Equal(ChangeStatusResult.Success, progress);
        Assert.Equal(ChangeStatusResult.Success, ready);
        Assert.Equal(ChangeStatusResult.Success, completed);
        Assert.Collection(flow.Messages,
            message => Assert.StartsWith("В ремонте", message),
            message => Assert.StartsWith("Готов к выдаче", message));
        Assert.Equal(3, await db.NotificationLogs.CountAsync());
        Assert.Equal(RepairStatus.Completed, (await db.RepairOrders.SingleAsync(x => x.Id == order.Id)).Status);
    }

    [PostgresFact]
    public async Task Workflow_ManualCancellationNotifiesClient()
    {
        await using var database = await Database.CreateAsync();
        await using var db = database.Context();
        var flow = new Flow(db, new Clock());
        var (order, token) = await flow.PendingAsync();
        await flow.Callback(token);
        await flow.Auth.ConfirmAsync(null, (await db.Set<AuthCode>().SingleAsync()).Code, orderId: order.Id);
        flow.Messages.Clear();
        var workflow = new OrderWorkflowService(new RepairOrderRepository(db), flow.Notifications,
            Mock.Of<IMapper>(), NullLogger<OrderWorkflowService>.Instance);

        var result = await workflow.ChangeStatusAsync(order.Id, RepairStatus.Cancelled);

        Assert.Equal(ChangeStatusResult.Success, result);
        Assert.StartsWith("Заявка отменена", Assert.Single(flow.Messages));
        var log = await db.NotificationLogs.SingleAsync(x => x.Subject == "Заявка отменена");
        Assert.Equal(NotificationDeliveryStatus.Sent, log.Status);
        Assert.Equal("42", log.Recipient);
    }
}
