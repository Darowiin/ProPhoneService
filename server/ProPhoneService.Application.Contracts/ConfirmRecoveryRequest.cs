using System.ComponentModel.DataAnnotations;

namespace ProPhoneService.Application.Contracts;

/// <summary>
/// Подтверждение замены привязанного профиля VK
/// </summary>
public sealed class ConfirmRecoveryRequest : RecoveryRequest
{
    /// <summary>
    /// Одноразовый код из сообщения в новом VK
    /// </summary>
    [Required]
    [RegularExpression(@"^[0-9]{6}$")]
    public string Code { get; init; } = "";
}
