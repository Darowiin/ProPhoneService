using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using ProPhoneService.Application.Contracts;
using ProPhoneService.Domain.Shared;
using ProPhoneService.Domain.Shared.Enum;

namespace ProPhoneService.Infrastructure.EfCore.Notifications;

/// <summary>
/// Поиск числового идентификатора пользователя по имени или ссылке на профиль VK
/// </summary>
public sealed partial class VkProfileResolver(HttpClient http, MessengerOptions options)
{
    [GeneratedRegex(@"^(?:@|(?:https?://)?(?:(?:www|m)\.)?vk\.(?:com|ru)/)?([a-zA-Z0-9_][a-zA-Z0-9_.-]{0,63})/?(?:[?#]\S*)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ProfilePattern();

    /// <summary>
    /// Вернуть числовой ID или null, если профиль не найден
    /// </summary>
    public async Task<string?> ResolveAsync(string? input, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;

        var match = ProfilePattern().Match(input.Trim());
        if (!match.Success) return null;

        var name = match.Groups[1].Value;
        var digits = name.StartsWith("id", StringComparison.OrdinalIgnoreCase) ? name[2..] : name;
        if (digits.Length > 0 && digits.All(char.IsAsciiDigit))
        {
            return long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0
                ? id.ToString(CultureInfo.InvariantCulture)
                : null;
        }

        if (!options.Vk.IsConfigured)
            throw new MessengerUnavailableException(MessengerChannel.Vk);

        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["access_token"] = options.Vk.Token,
            ["v"] = options.Vk.ApiVersion,
            ["user_ids"] = name,
        });

        try
        {
            using var response = await http.PostAsync("users.get", content, ct);
            response.EnsureSuccessStatusCode();

            using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct),
                cancellationToken: ct);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new MessengerUnavailableException(MessengerChannel.Vk);

            if (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object
                && error.TryGetProperty("error_code", out var number) && number.ValueKind == JsonValueKind.Number
                && number.TryGetInt32(out var errorCode) && errorCode == 113)
                return null;

            if (!root.TryGetProperty("response", out var users) || users.ValueKind != JsonValueKind.Array)
                throw new MessengerUnavailableException(MessengerChannel.Vk);

            if (users.GetArrayLength() != 1 || users[0].ValueKind != JsonValueKind.Object
                || users[0].TryGetProperty("deactivated", out _)
                || !users[0].TryGetProperty("id", out var value) || value.ValueKind != JsonValueKind.Number
                || !value.TryGetInt64(out var userId) || userId <= 0)
                return null;

            return userId.ToString(CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException
            || ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw new MessengerUnavailableException(MessengerChannel.Vk);
        }
    }
}
