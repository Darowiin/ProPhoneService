using Microsoft.AspNetCore.HttpOverrides;
using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using ProPhoneService.Api.Auth;
using ProPhoneService.Domain.Shared.Auditing;
using ProPhoneService.Application;
using ProPhoneService.Application.Contracts;
using ProPhoneService.Application.Services;
using ProPhoneService.Domain.Shared;
using ProPhoneService.Infrastructure.EfCore;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("Default");
if (string.IsNullOrWhiteSpace(connectionString) && !builder.Environment.IsDevelopment())
{
    throw new InvalidOperationException(
        "Строка подключения 'Default' не задана; задайте ConnectionStrings__Default в окружении");
}

builder.Services.AddRepositories(connectionString);
builder.Services.AddControllers().AddJsonOptions(options =>
    options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false)));

builder.Services.AddApplicationServices();

// Пустые настройки допустимы в Development, отправка в ненастроенный канал вернёт 503
var messengerOptions = builder.Configuration.GetSection("Messengers").Get<MessengerOptions>() ?? new();
if (!builder.Environment.IsDevelopment()
    && !messengerOptions.Vk.IsConfigured)
{
    throw new InvalidOperationException("Messengers: задайте настройки VK в окружении");
}
builder.Services.AddSingleton(messengerOptions);
builder.Services.AddNotifier();

// Заголовки принимаются только от явно доверенных прокси и стандартного loopback
var knownProxies = (builder.Configuration["ReverseProxy:KnownProxies"] ?? "")
    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
    .Select(address => IPAddress.TryParse(address, out var ip)
        ? ip
        : throw new InvalidOperationException($"ReverseProxy:KnownProxies: некорректный IP '{address}'"))
    .ToArray();

builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.ForwardLimit = 1;

    foreach (var ip in knownProxies)
    {
        options.KnownProxies.Add(ip);

        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            options.KnownProxies.Add(ip.MapToIPv6());
        }
    }
});

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("messenger-links", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.MapToIPv6().ToString() ?? "unknown", _ => new()
            {
                PermitLimit = 10,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true,
            }));
});

builder.Services.AddOptions<WorkshopOptions>()
    .Bind(builder.Configuration.GetSection("Workshop"))
    .Validate(o => o.Validate() is null, "Некорректные настройки Workshop")
    .ValidateOnStart();

builder.Services.AddSingleton(sp => sp.GetRequiredService<IOptions<WorkshopOptions>>().Value);

// Каждое окружение должно явно задать свой ключ подписи JWT
var jwtKey = builder.Configuration["Jwt:Key"];
if (string.IsNullOrWhiteSpace(jwtKey))
{
    throw new InvalidOperationException("Jwt:Key не задана; задайте Jwt__Key в окружении");
}
if (jwtKey.Trim() is "dev-only-signing-key-not-for-production" or "change-me-32-chars-minimum-secret")
{
    throw new InvalidOperationException("Jwt:Key содержит опубликованный шаблонный ключ; задайте новый случайный ключ");
}
if (Encoding.UTF8.GetByteCount(jwtKey) < 32)
{
    throw new InvalidOperationException("Jwt:Key должна содержать не менее 32 байт UTF-8 для HS256");
}

builder.Services.AddOptions<AuthOptions>()
    .Bind(builder.Configuration.GetSection("Auth"))
    .Validate(o => string.IsNullOrWhiteSpace(o.MasterPhone) || PhoneNormalizer.TryNormalize(o.MasterPhone, out _),
        "Некорректный Auth:MasterPhone - укажите телефон мастера или оставьте пустым")
    .Validate(o => string.IsNullOrWhiteSpace(o.MasterPhone) ? o.MasterVkUserId == 0 : o.MasterVkUserId > 0,
        "Auth: задайте MasterPhone и доверенный MasterVkUserId вместе")
    .Validate(o => o.MaxFailedCodeAttempts > 0 && o.LockoutMinutes > 0
        && o.RequestCodeCooldownSeconds > 0, "Auth: ограничения должны быть положительными")
    .ValidateOnStart();

var jwtOptions = new JwtOptions
{
    Key = jwtKey,
    Issuer = builder.Configuration["Jwt:Issuer"] ?? "ProPhoneService",
    Audience = builder.Configuration["Jwt:Audience"] ?? "ProPhoneService",
};
builder.Services.AddSingleton(jwtOptions);

builder.Services.AddSingleton(sp => sp.GetRequiredService<IOptions<AuthOptions>>().Value);

builder.Services.AddOptions<NotificationOptions>()
    .Bind(builder.Configuration.GetSection("Notifications"))
    .Validate(o => o.MaxAttempts >= 1, "Notifications:MaxAttempts должен быть не меньше 1")
    .Validate(o => o.RetryDelay >= TimeSpan.Zero, "Notifications:RetryDelay не может быть отрицательным")
    .ValidateOnStart();

builder.Services.AddSingleton(sp => sp.GetRequiredService<IOptions<NotificationOptions>>().Value);

// Проверка access-токена: симметричный ключ, issuer/audience, роль из клейма "role"
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.MapInboundClaims = false;
        options.Events = new JwtBearerEvents
        {
            OnTokenValidated = async context =>
            {
                var principal = context.Principal!;
                var version = principal.FindFirst(AuthClaims.SessionVersion)?.Value ?? "0";
                var accounts = context.HttpContext.RequestServices.GetRequiredService<ProPhoneService.Domain.Repositories.IAccountRepository>();
                if (!Guid.TryParse(principal.FindFirst(AuthClaims.Subject)?.Value, out var accountId)
                    || !int.TryParse(version, out var expected)
                    || !await accounts.IsSessionCurrentAsync(accountId, expected, context.HttpContext.RequestAborted))
                {
                    context.Fail("Сессия завершена");
                }
            },
        };
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidIssuer = jwtOptions.Issuer,
            ValidAudience = jwtOptions.Audience,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtOptions.Key!)),
            NameClaimType = AuthClaims.Subject,
            RoleClaimType = AuthClaims.Role,
            ClockSkew = TimeSpan.FromSeconds(30),
        };
    });
builder.Services.AddAuthorization();

// Аккаунт запроса - источник полей аудита "кто изменил"
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentActor, HttpContextCurrentActor>();

var app = builder.Build();

app.UseForwardedHeaders();

app.MapGet("/health", () => Results.Text("Healthy"));

app.Use(async (context, next) =>
{
    try
    {
        await next(context);
    }
    catch (MessengerUnavailableException ex) when (!context.Response.HasStarted)
    {
        await Results.Problem(statusCode: 503, title: "Мессенджер временно недоступен", detail: ex.Message,
            extensions: new Dictionary<string, object?> { ["offlineOrderAvailable"] = true }).ExecuteAsync(context);
    }
});
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();

if (!string.IsNullOrWhiteSpace(connectionString))
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<ProPhoneServiceDbContext>();

    var migrateOnStartup = builder.Configuration.GetValue<bool?>("Database:MigrateOnStartup")
        ?? app.Environment.IsDevelopment();

    if (migrateOnStartup)
    {
        app.Logger.LogInformation("Применение миграций БД при запуске в окружении {Environment}",
            app.Environment.EnvironmentName);

        await db.Database.MigrateAsync();

        app.Logger.LogInformation("Миграции БД применены, схема актуальна");
    }
    else
    {
        app.Logger.LogInformation("Автоматическое применение миграций БД при запуске отключено");
    }

    // Мастер-аккаунт: апсерт роли Master для Auth:MasterPhone (пусто - пропуск)
    await scope.ServiceProvider.GetRequiredService<MasterAccountSeeder>().EnsureAsync();
}
app.Run();
