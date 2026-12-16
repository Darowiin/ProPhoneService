using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ProPhoneService.Domain.Model;
using ProPhoneService.Domain.Shared.Enum;
using static ProPhoneService.Api.Tests.MessengerBindingPersistenceTests;

namespace ProPhoneService.Api.Tests;

/// <summary>
/// Создание, откат и повторное применение миграций текущей схемы
/// </summary>
public class InitialMigrationPersistenceTests
{
    [PostgresFact]
    public async Task BackfillClientPhones_OnlyAssignsUnambiguousAvailableNumbers()
    {
        await using var database = await Database.CreateAsync(migrate: false);
        await using var db = database.Context();
        await db.GetService<IMigrator>().MigrateAsync("20261210173700_AddAccountRecovery");

        void AddClient(string recipient, string phone, string? saved = null)
        {
            var client = new Client { Id = Guid.NewGuid(), Name = recipient, Phone = saved };
            var account = new Account { Id = Guid.NewGuid(), ClientId = client.Id };
            db.AddRange(client, account, new MessengerBinding
            {
                Id = Guid.NewGuid(), AccountId = account.Id, Channel = MessengerChannel.Vk,
                RecipientId = recipient, Phone = phone, TokenHash = recipient, LinkedAt = DateTime.UtcNow,
            });
        }

        AddClient("1", "+79000000001");
        AddClient("2", "+79000000002");
        AddClient("3", "+79000000002");
        AddClient("4", "+79000000004", "+79000000005");
        AddClient("5", "+79000000005");
        await db.SaveChangesAsync();

        await db.Database.MigrateAsync();

        var phones = await db.Set<Client>().OrderBy(c => c.Name).Select(c => c.Phone).ToArrayAsync();
        Assert.Equal(new string?[] { "+79000000001", null, null, "+79000000005", null }, phones);
    }

    [PostgresFact]
    public async Task Migrations_CreateCurrentSchemaAndCanBeRolledBackAndReapplied()
    {
        await using var database = await Database.CreateAsync(migrate: false);
        await using var db = database.Context();
        var migrator = db.GetService<IMigrator>();

        await db.Database.MigrateAsync();
        await db.Database.MigrateAsync();

        var migrations = db.Database.GetMigrations().ToArray();
        Assert.EndsWith("_InitialCreate", migrations[0]);
        Assert.Contains(migrations, name => name.EndsWith("_ScopeVkCodesToBindings", StringComparison.Ordinal));
        Assert.Equal(migrations, await db.Database.GetAppliedMigrationsAsync());
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.False(db.Database.HasPendingModelChanges());
        Assert.Equal(new[]
        {
            "account", "auth_code", "client", "device", "messenger_binding", "notification_log",
            "repair_order", "repair_order_service", "repair_status_history", "service",
        }, await db.Database.SqlQueryRaw<string>(
            """
            SELECT table_name AS "Value" FROM information_schema.tables
            WHERE table_schema = 'public' AND table_name <> '__EFMigrationsHistory'
            ORDER BY table_name
            """).ToArrayAsync());
        Assert.Equal(10, await db.Services.CountAsync());
        Assert.All(await db.Services.AsNoTracking().ToListAsync(), service => Assert.True(service.IsActive));
        Assert.Empty(await db.Database.SqlQueryRaw<string>(
            """
            SELECT column_name AS "Value" FROM information_schema.columns
            WHERE table_schema = 'public' AND column_name IN ('email', 'contact_email')
            """).ToListAsync());

        await migrator.MigrateAsync("0");

        Assert.Empty(await db.Database.GetAppliedMigrationsAsync());
        Assert.Equal(0, await db.Database.SqlQueryRaw<int>(
            """
            SELECT count(*)::int AS "Value" FROM information_schema.tables
            WHERE table_schema = 'public' AND table_name <> '__EFMigrationsHistory'
            """).SingleAsync());
        Assert.Equal(0, await db.Database.SqlQueryRaw<int>(
            """
            SELECT count(*)::int AS "Value" FROM information_schema.sequences
            WHERE sequence_schema = 'public' AND sequence_name = 'repair_order_number_seq'
            """).SingleAsync());

        await db.Database.MigrateAsync();

        Assert.Equal(migrations, await db.Database.GetAppliedMigrationsAsync());
        Assert.Equal(10, await db.Services.CountAsync());
    }
}
