using System.Net;
using Microsoft.AspNetCore.TestHost;
using ProPhoneService.Infrastructure.EfCore.Notifications;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using static ProPhoneService.Api.Tests.MessengerBindingPersistenceTests;

namespace ProPhoneService.Api.Tests;

public class ProgramStartupTests
{
    internal static WebApplicationFactory<Program> Factory(string environment, Action<IWebHostBuilder>? configure = null) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(host =>
        {
            host.UseSetting(WebHostDefaults.EnvironmentKey, environment);
            host.UseSetting("ConnectionStrings:Default", "Host=unused");
            host.UseSetting("Database:MigrateOnStartup", "false");
            host.UseSetting("Auth:MasterPhone", "");
            host.UseSetting("Jwt:Key", new string('p', 48));
            host.UseSetting("Messengers:Vk:Token", "vk-test-token");
            host.UseSetting("Messengers:Vk:GroupId", "123");
            host.ConfigureTestServices(services =>
            {
                var polling = services.Single(x => x.ImplementationType == typeof(VkLongPollService));
                services.Remove(polling);

                var expiration = services.Single(x => x.ImplementationType == typeof(PendingOrderExpirationService));
                services.Remove(expiration);
            });
            configure?.Invoke(host);
        });

    [Fact]
    public void Startup_InvalidTrustedProxyAddress_FailsFast()
    {
        using var factory = Factory("Development", host => host.UseSetting("ReverseProxy:KnownProxies", "not-an-ip"));

        var exception = Assert.Throws<InvalidOperationException>(() => factory.CreateClient());

        Assert.Contains("ReverseProxy:KnownProxies", exception.Message);
    }

    [Fact]
    public void Startup_ProductionWithoutConnectionString_FailsFast()
    {
        using var factory = Factory("Production", host => host.UseSetting("ConnectionStrings:Default", ""));

        var exception = Assert.Throws<InvalidOperationException>(() => factory.CreateClient());

        Assert.Contains("Строка подключения", exception.Message);
    }

    [Fact]
    public async Task Startup_ProductionWithMessengers_Starts()
    {
        using var factory = Factory("Production");
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [PostgresTheory]
    [InlineData("Development", true)]
    [InlineData("Development", false)]
    [InlineData("Production", true)]
    [InlineData("Production", false)]
    public async Task Startup_MigrationsFollowExplicitSetting(string environment, bool migrateOnStartup)
    {
        await using var database = await Database.CreateAsync(migrate: false);
        await using var context = database.Context();
        using var factory = Factory(environment, host =>
        {
            host.UseSetting("ConnectionStrings:Default", context.Database.GetConnectionString());
            host.UseSetting("Database:MigrateOnStartup", migrateOnStartup.ToString());
        });

        using var client = factory.CreateClient();
        var response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var applied = await context.Database.GetAppliedMigrationsAsync();
        if (migrateOnStartup)
        {
            Assert.NotEmpty(applied);
            Assert.Empty(await context.Database.GetPendingMigrationsAsync());
        }
        else
        {
            Assert.Empty(applied);
        }
    }

    [Theory]
    [InlineData("Vk")]
    public void Startup_ProductionWithoutMessengerSettings_FailsFast(string channel)
    {
        using var factory = Factory("Production", host => host.UseSetting($"Messengers:{channel}:Token", ""));

        var exception = Assert.Throws<InvalidOperationException>(() => factory.CreateClient());

        Assert.Contains("Messengers", exception.Message);
    }

    [Theory]
    [InlineData("Development", "")]
    [InlineData("Development", "   ")]
    [InlineData("Production", "")]
    [InlineData("Production", "   ")]
    public void Startup_BlankJwtKey_FailsFast(string environment, string key)
    {
        using var factory = Factory(environment, host => host.UseSetting("Jwt:Key", key));

        var exception = Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
        Assert.Contains("Jwt:Key", exception.Message);
    }

    [Theory]
    [InlineData("Development", "change-me-32-chars-minimum-secret")]
    [InlineData("Development", "dev-only-signing-key-not-for-production")]
    [InlineData("Production", "change-me-32-chars-minimum-secret")]
    [InlineData("Production", "dev-only-signing-key-not-for-production")]
    public void Startup_PublishedJwtKey_FailsFast(string environment, string key)
    {
        using var factory = Factory(environment, host => host.UseSetting("Jwt:Key", key));

        var exception = Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
        Assert.Contains("шаблонный ключ", exception.Message);
        Assert.DoesNotContain(key, exception.Message);
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Production")]
    public async Task Startup_RandomJwtKey_Starts(string environment)
    {
        var key = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        using var factory = Factory(environment, host => host.UseSetting("Jwt:Key", key));
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public void Startup_ShortJwtKey_FailsBeforeServingRequests()
    {
        using var factory = Factory("Development", host => host.UseSetting("Jwt:Key", new string('x', 31)));

        var exception = Assert.Throws<InvalidOperationException>(() => factory.CreateClient());

        Assert.Contains("32", exception.Message);
    }

    [Fact]
    public async Task Startup_DevelopmentWithoutConnectionStringAndMessengers_Starts()
    {
        using var factory = Factory("Development", host =>
        {
            host.UseSetting("ConnectionStrings:Default", "");
            host.UseSetting("Messengers:Vk:Token", "");
        });
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
