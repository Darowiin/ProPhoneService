using System.ComponentModel.DataAnnotations;

namespace ProPhoneService.Application.Contracts;

/// <summary>
/// Запрос одноразового кода через привязку VK
/// </summary>
public record RequestCodeRequest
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
    /// ID, короткое имя или ссылка на профиль VK
    /// </summary>
    [StringLength(512)]
    public string? VkUserId { get; init; }
}
