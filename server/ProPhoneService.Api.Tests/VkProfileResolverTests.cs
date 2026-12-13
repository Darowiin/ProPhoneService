using ProPhoneService.Infrastructure.EfCore.Notifications;

namespace ProPhoneService.Api.Tests;

public class VkProfileResolverTests
{
    [Theory]
    [InlineData("username")]
    [InlineData("@username")]
    [InlineData("vk.ru/username")]
    [InlineData("https://vk.com/username")]
    [InlineData("https://m.vk.ru/username/?from=profile")]
    public async Task Resolve_ProfileName_RequestsOneUser(string input)
    {
        var handler = new MessengerDeliveryTests.Handler("""{"response":[{"id":42}]}""");
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.vk.com/method/") };
        var resolver = new VkProfileResolver(http, MessengerDeliveryTests.Options());

        Assert.Equal("42", await resolver.ResolveAsync(input, default));
        Assert.Equal("https://api.vk.com/method/users.get", handler.Url);
        Assert.Contains("user_ids=username", handler.Body);
    }

    [Theory]
    [InlineData("42", "42")]
    [InlineData("https://vk.com/id42", "42")]
    [InlineData("https://example.org/username", null)]
    [InlineData("https://vk.ru/user/photos", null)]
    [InlineData("one,two", null)]
    [InlineData("0", null)]
    public async Task Resolve_NumericOrInvalidInput_SkipsLookup(string input, string? expected)
    {
        var handler = new MessengerDeliveryTests.Handler("{}");
        using var http = new HttpClient(handler);
        var resolver = new VkProfileResolver(http, MessengerDeliveryTests.Options());

        Assert.Equal(expected, await resolver.ResolveAsync(input, default));
        Assert.Equal(0, handler.Calls);
    }
}
