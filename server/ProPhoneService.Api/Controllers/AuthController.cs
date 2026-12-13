using ProPhoneService.Infrastructure.EfCore.Notifications;
using Microsoft.AspNetCore.Mvc;
using ProPhoneService.Application.Contracts;
using ProPhoneService.Application.Services;
using ProPhoneService.Domain.Shared;
using ProPhoneService.Domain.Exceptions;

namespace ProPhoneService.Api.Controllers;

/// <summary>
/// Вход по коду из сообщения VK: запрос кода через VK, подтверждение, ротация refresh-токена
/// </summary>
[ApiController]
[Route("api/auth")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class AuthController(AuthService authService, AuthOptions authOptions, VkProfileResolver profiles) : ControllerBase
{
    /// <summary>
    /// Запросить одноразовый код через VK
    /// </summary>
    /// <param name="request">Номер заявки, VK ID или телефон ранее привязанного аккаунта</param>
    [HttpPost("request-code")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> RequestCode(
        [FromBody] RequestCodeRequest request,
        CancellationToken cancellationToken = default)
    {
        var vkUserId = await profiles.ResolveAsync(request.VkUserId, cancellationToken);
        if (request.VkUserId is not null && vkUserId is null)
            return Problem(statusCode: 400, detail: "Проверьте VK ID, короткое имя или ссылку на профиль.");

        var outcome = await authService.RequestCodeAsync(request.Phone, cancellationToken, request.OrderId, vkUserId);

        return MapOutcome(outcome);
    }

    /// <summary>
    /// Подтвердить заявку или вход кодом VK: для новой привязки создаётся аккаунт,
    /// выдаются access и refresh-токены (refresh - HttpOnly cookie)
    /// </summary>
    /// <param name="request">Идентификатор запроса и код VK</param>
    [HttpPost("confirm")]
    [ProducesResponseType<AuthResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Confirm(
        [FromBody] ConfirmAuthRequest request,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var vkUserId = await profiles.ResolveAsync(request.VkUserId, cancellationToken);
            if (request.VkUserId is not null && vkUserId is null)
                return Problem(statusCode: 400, detail: "Проверьте VK ID, короткое имя или ссылку на профиль.");

            var outcome = await authService.ConfirmAsync(request.Phone, request.Code, cancellationToken, request.OrderId, vkUserId, request.ReplaceRecoveryCode);
            return HandleSession(outcome);
        }
        catch (ConcurrencyConflictException)
        {
            return Conflict(new ProblemDetails
            {
                Title = "Заявка была изменена",
                Detail = "Обновите данные заявки и проверьте срок подтверждения",
            });
        }
    }

    /// <summary>
    /// Ротация сессии: погасить текущий refresh-токен и выдать новую пару токенов;
    /// повторное использование погашенного token даёт 401
    /// </summary>
    [HttpPost("refresh")]
    [ProducesResponseType<AuthResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Refresh(CancellationToken cancellationToken = default)
    {
        var outcome = await authService.Refresh(GetRefreshToken(), cancellationToken);

        return HandleSession(outcome);
    }

    private ObjectResult MapOutcome(AuthOutcome outcome)
    {
        return StatusCode(outcome.StatusCode, new ProblemDetails
        {
            Title = outcome.ErrorTitle,
            Detail = outcome.ErrorDetail,
        });
    }

    private ObjectResult HandleSession(AuthOutcome outcome)
    {
        if (outcome.Tokens is null)
        {
            return StatusCode(outcome.StatusCode, new ProblemDetails
            {
                Title = outcome.ErrorTitle,
                Detail = outcome.ErrorDetail,
            });
        }

        SetRefreshCookie(outcome.Tokens.RefreshToken);

        return Ok(new AuthResponse(
            outcome.Tokens.AccountId,
            outcome.Tokens.ClientId,
            outcome.Tokens.Role,
            outcome.Tokens.AccessToken,
            outcome.Tokens.AccessTokenExpiresAtUtc) { RecoveryCode = outcome.RecoveryCode });
    }

    private void SetRefreshCookie(string refreshToken)
    {
        Response.Cookies.Append("refresh_token", refreshToken, new CookieOptions
        {
            HttpOnly = true,
            Secure = Request.IsHttps,
            SameSite = SameSiteMode.Lax,
            MaxAge = TimeSpan.FromDays(authOptions.RefreshTokenLifetimeDays),
            Path = "/api/auth",
        });
    }

    private string? GetRefreshToken()
    {
        return Request.Cookies["refresh_token"];
    }
}
