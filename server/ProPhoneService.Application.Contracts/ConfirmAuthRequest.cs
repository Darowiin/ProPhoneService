using System.ComponentModel.DataAnnotations;

namespace ProPhoneService.Application.Contracts;

/// <summary>
/// Запрос подтверждения заявки или входа кодом VK
/// </summary>
public record ConfirmAuthRequest
{
    /// <summary>
    /// Телефон ранее привязанного аккаунта. Укажите только один способ поиска привязки.
    /// </summary>
    public string? Phone { get; init; }

    /// <summary>
    /// Идентификатор гостевой заявки
    /// </summary>
    public Guid? OrderId { get; init; }

    /// <summary>
    /// Числовой ID профиля VK для входа
    /// </summary>
    public string? VkUserId { get; init; }

    /// <summary>
    /// Одноразовый код (6 цифр)
    /// </summary>
    [Required(ErrorMessage = "Введите код")]
    [RegularExpression(@"^\d{6}$", ErrorMessage = "Код должен состоять из 6 цифр")]
    public string Code { get; init; } = "";

    /// <summary>
    /// Признак замены резервного кода после подтверждения входа
    /// </summary>
    public bool ReplaceRecoveryCode { get; init; }
}
