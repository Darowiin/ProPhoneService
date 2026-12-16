using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using ProPhoneService.Application.Contracts;
using ProPhoneService.Domain.Model;
using ProPhoneService.Domain.Shared.Enum;
using static ProPhoneService.Api.Tests.MessengerBindingPersistenceTests;

namespace ProPhoneService.Api.Tests;

public class MasterClientsEndpointTests
{
    [PostgresFact]
    public async Task Clients_OnlyMasterCanSearchAndPageThroughCustomers()
    {
        await using var database = await Database.CreateAsync();
        await using var db = database.Context();

        var master = new Account { Id = Guid.NewGuid(), ClientId = Guid.NewGuid(), Role = AccountRole.Master };
        var client = new Client { Id = Guid.NewGuid(), Name = "Анна", Phone = "+79001234567" };
        var account = new Account { Id = Guid.NewGuid(), ClientId = client.Id };
        var device = new Device { Id = Guid.NewGuid(), Manufacturer = "Test", Model = "Test", Type = DeviceType.Phone };
        var order = RepairOrder.Create(client.Id, device.Id);

        db.AddRange(master, new Client { Id = master.ClientId, Name = "Мастер" }, client, account, device, order);
        for (var i = 0; i < 25; i++)
        {
            db.Add(new Client { Id = Guid.NewGuid(), Name = "Иван" });
        }

        await db.SaveChangesAsync();

        using var factory = ProgramStartupTests.Factory("Development", host =>
        {
            host.UseSetting("ConnectionStrings:Default", db.Database.GetConnectionString());
            host.UseSetting("Jwt:Key", TestJwt.Key);
        });
        using var http = factory.CreateClient();
        const string url = "/api/master/clients";

        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync(url)).StatusCode);
        http.WithToken(TestJwt.ForClient(client.Id, account.Id));
        Assert.Equal(HttpStatusCode.Forbidden, (await http.GetAsync(url)).StatusCode);
        http.WithToken(TestJwt.ForMaster(master.Id));
        Assert.Equal(HttpStatusCode.BadRequest, (await http.GetAsync(url + "?page=0")).StatusCode);

        var first = await http.GetFromJsonAsync<MasterClientsPage>(url);
        var second = await http.GetFromJsonAsync<MasterClientsPage>(url + "?page=2");
        Assert.Equal(26, first!.Total);
        Assert.Equal(25, first.Items.Count);
        Assert.DoesNotContain(Assert.Single(second!.Items).Id, first.Items.Select(item => item.Id));
        Assert.Contains(first.Items, item => item.Phone is null && item.OrderCount == 0 && item.LastOrderAt is null);

        foreach (var term in new[] { "анн", "8 (900) 123-45-67", "34567" })
        {
            var page = await http.GetFromJsonAsync<MasterClientsPage>(url + "?search=" + Uri.EscapeDataString(term));
            var found = Assert.Single(page!.Items);
            Assert.Equal(client.Id, found.Id);
            Assert.Equal(1, found.OrderCount);
            Assert.NotNull(found.LastOrderAt);
        }

        var empty = await http.GetFromJsonAsync<MasterClientsPage>(url + "?search=%25");
        Assert.Empty(empty!.Items);
    }
}
