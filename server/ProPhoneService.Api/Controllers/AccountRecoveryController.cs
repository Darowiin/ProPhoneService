using ProPhoneService.Application.Contracts;
using ProPhoneService.Infrastructure.EfCore.Notifications;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using ProPhoneService.Infrastructure.EfCore;

namespace ProPhoneService.Api.Controllers;

/// <summary>
/// Самостоятельное восстановление доступа клиента через VK
/// </summary>
[ApiController]
[Route("api/auth/recovery")]
[EnableRateLimiting("messenger-links")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class AccountRecoveryController(VkAccountRecoveryService recovery, VkProfileResolver profiles) : ControllerBase
{
    [HttpPost("request")]
    public async Task<IActionResult> RequestConfirmation(RecoveryRequest request, CancellationToken ct)
    {
        var id = await profiles.ResolveAsync(request.VkUserId, ct);
        return Map(id is null ? RecoveryResult.Invalid : await recovery.RequestAsync(request.RecoveryCode, id, ct));
    }

    [HttpPost("confirm")]
    public async Task<IActionResult> Confirm(ConfirmRecoveryRequest request, CancellationToken ct)
    {
        var id = await profiles.ResolveAsync(request.VkUserId, ct);
        return Map(id is null ? RecoveryResult.Invalid : await recovery.ConfirmAsync(request.RecoveryCode, id, request.Code, ct));
    }

    private IActionResult Map(RecoveryResult result) => result switch
    {
        RecoveryResult.Success => NoContent(),
        RecoveryResult.Wait => Problem(statusCode: 429, detail: "Повторите попытку позже."),
        RecoveryResult.RecipientUnavailable => Problem(statusCode: 409, detail: "Этот VK уже связан с кабинетом."),
        _ => Problem(statusCode: 400, detail: "Проверьте резервный код, VK ID и срок действия подтверждения."),
    };
}
