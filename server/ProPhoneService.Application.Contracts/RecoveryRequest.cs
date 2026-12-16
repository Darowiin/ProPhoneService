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
    /// ID, короткое имя или ссылка на новый профиль VK
    /// </summary>
    [Required]
    [StringLength(512)]
    public string VkUserId { get; init; } = "";
}
