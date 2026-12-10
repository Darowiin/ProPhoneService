using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ProPhoneService.Domain.Model;

namespace ProPhoneService.Infrastructure.EfCore.Configurations;

/// <summary>
/// Конфигурация сущности <see cref="AuthCode"/>
/// </summary>
public class AuthCodeConfiguration : IEntityTypeConfiguration<AuthCode>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<AuthCode> builder)
    {
        builder.HasIndex(x => x.BindingId).IsUnique();
        builder.HasOne<MessengerBinding>().WithMany().HasForeignKey(x => x.BindingId).OnDelete(DeleteBehavior.Cascade);
    }
}
