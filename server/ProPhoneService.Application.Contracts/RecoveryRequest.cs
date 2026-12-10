using System.ComponentModel.DataAnnotations;

namespace ProPhoneService.Application.Contracts;

/// <summary>
/// Запрос кода подтверждения для переноса кабинета в новый VK
/// </summary>
public class RecoveryRequest
{
    /// <summary>
    /// Резервный код кабинета
    /// </summary>
    [Required]
    [StringLength(64)]
    public string RecoveryCode { get; init; } = "";

    /// <summary>
    /// Числовой идентификатор нового профиля VK
    /// </summary>
    [Required]
    [StringLength(19)]
    public string VkUserId { get; init; } = "";
}
