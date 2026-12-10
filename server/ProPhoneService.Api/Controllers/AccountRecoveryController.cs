using ProPhoneService.Application.Contracts;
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
public class AccountRecoveryController(VkAccountRecoveryService recovery) : ControllerBase
{
    [HttpPost("request")]
    public async Task<IActionResult> RequestConfirmation(RecoveryRequest request, CancellationToken ct) =>
        Map(await recovery.RequestAsync(request.RecoveryCode, request.VkUserId, ct));

    [HttpPost("confirm")]
    public async Task<IActionResult> Confirm(ConfirmRecoveryRequest request, CancellationToken ct) =>
        Map(await recovery.ConfirmAsync(request.RecoveryCode, request.VkUserId, request.Code, ct));

    private IActionResult Map(RecoveryResult result) => result switch
    {
        RecoveryResult.Success => NoContent(),
        RecoveryResult.Wait => Problem(statusCode: 429, detail: "Повторите попытку позже."),
        RecoveryResult.RecipientUnavailable => Problem(statusCode: 409, detail: "Этот VK уже связан с кабинетом."),
        _ => Problem(statusCode: 400, detail: "Проверьте резервный код, VK ID и срок действия подтверждения."),
    };
}
