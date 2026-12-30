using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Text;
using System.Threading.RateLimiting;
using Dongi.Api.Auth;
using Dongi.Api.Data;
using Dongi.Api.DTOs;
using Dongi.Api.Services;
using Dongi.Api.Startup;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.IdentityModel.Tokens;

var builder = WebApplication.CreateBuilder(args);

// ---------------------------------------------------------------------------
// Configuration validation (fail fast on missing security-critical settings)
// ---------------------------------------------------------------------------
var jwtSettings = builder.Configuration
    .GetSection(JwtSettings.SectionName)
    .Get<JwtSettings>() ?? new JwtSettings();
jwtSettings.EnsureValid();

var otpSettings = builder.Configuration
    .GetSection(OtpSettings.SectionName)
    .Get<OtpSettings>() ?? new OtpSettings();
otpSettings.EnsureValid();

var rateLimitingSettings = builder.Configuration
    .GetSection(RateLimitingSettings.SectionName)
    .Get<RateLimitingSettings>() ?? new RateLimitingSettings();
rateLimitingSettings.EnsureValid();

var groupSettings = builder.Configuration
    .GetSection(GroupSettings.SectionName)
    .Get<GroupSettings>() ?? new GroupSettings();
groupSettings.EnsureValid();

// ---------------------------------------------------------------------------
// Services
// ---------------------------------------------------------------------------
builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddDongiSwagger();

// Secrets stay out of appsettings.json; supply them through user-secrets,
// environment variables, or a local (git-ignored) file.
builder.Services.Configure<MongoDbSettings>(
    builder.Configuration.GetSection(MongoDbSettings.SectionName));
builder.Services.Configure<SmsSettings>(
    builder.Configuration.GetSection(SmsSettings.SectionName));
builder.Services.Configure<JwtSettings>(
    builder.Configuration.GetSection(JwtSettings.SectionName));
builder.Services.Configure<OtpSettings>(
    builder.Configuration.GetSection(OtpSettings.SectionName));
builder.Services.Configure<RateLimitingSettings>(
    builder.Configuration.GetSection(RateLimitingSettings.SectionName));
builder.Services.Configure<GroupSettings>(
    builder.Configuration.GetSection(GroupSettings.SectionName));

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<MongoDbContext>();
builder.Services.AddSingleton<IOtpCodeRepository, MongoOtpCodeRepository>();
builder.Services.AddSingleton<IOtpRequestLimiter, MongoOtpRequestLimiter>();
builder.Services.AddSingleton<IUserRepository, MongoUserRepository>();
builder.Services.AddSingleton<IGroupRepository, MongoGroupRepository>();
builder.Services.AddSingleton<IExpenseRepository, MongoExpenseRepository>();
builder.Services.AddHostedService<MongoIndexInitializer>();

builder.Services.AddSingleton<IOtpCodeHasher, OtpCodeHasher>();
builder.Services.AddSingleton<IJwtTokenService, JwtTokenService>();
builder.Services.AddSingleton<IOtpService, OtpService>();
builder.Services.AddSingleton<IAuthService, AuthService>();
builder.Services.AddSingleton<IInviteCodeGenerator, InviteCodeGenerator>();
builder.Services.AddSingleton<IGroupService, GroupService>();
builder.Services.AddSingleton<IExpenseService, ExpenseService>();

// SMS provider selection. ConsoleSmsSender logs the message (and thus the code)
// and is only used for local development or when explicitly configured.
var smsProvider = builder.Configuration
    .GetSection(SmsSettings.SectionName)
    .Get<SmsSettings>()?.Provider;

if (builder.Environment.IsDevelopment() ||
    string.Equals(smsProvider, "Console", StringComparison.OrdinalIgnoreCase))
{
    builder.Services.AddSingleton<ISmsSender, ConsoleSmsSender>();
}
else
{
    builder.Services.AddSingleton<ISmsSender, UnavailableSmsSender>();
}

// Access tokens are HS256 JWTs with a configurable lifetime (7 days by default).
// Bearer options are post-configured from IOptions<JwtSettings> so tests and
// deployments that replace the settings through DI get matching validation.
builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer();
builder.Services
    .AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
    .Configure<Microsoft.Extensions.Options.IOptions<JwtSettings>>((options, configuredSettings) =>
    {
        var settings = configuredSettings.Value;

        options.MapInboundClaims = false;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = settings.Issuer,
            ValidateAudience = true,
            ValidAudience = settings.Audience,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(
                Encoding.UTF8.GetBytes(settings.Secret)),
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromSeconds(30),
            NameClaimType = JwtRegisteredClaimNames.Sub,
        };
    });
builder.Services.AddAuthorization();

// Allow frontend clients to call the API. Origins come from
// Cors:AllowedOrigins; a single "*" entry allows any origin, which is useful
// for local/LAN testing. Requests authenticate with bearer tokens (no cookies),
// so AllowAnyOrigin does not expose ambient credentials.
var configuredOrigins = builder.Configuration
    .GetSection($"{CorsSettings.SectionName}:{nameof(CorsSettings.AllowedOrigins)}")
    .Get<string[]>();

var allowedOrigins = configuredOrigins is { Length: > 0 }
    ? configuredOrigins
    : [CorsSettings.DefaultFrontendOrigin];

builder.Services.AddCors(options =>
{
    options.AddPolicy(CorsSettings.FrontendPolicy, policy =>
    {
        if (allowedOrigins.Contains("*", StringComparer.Ordinal))
        {
            policy.AllowAnyOrigin();
        }
        else
        {
            policy.WithOrigins(allowedOrigins);
        }

        policy.AllowAnyHeader().AllowAnyMethod();
    });
});

// Per-IP throttling for the unauthenticated auth endpoints. The phone-based OTP
// limit lives in Mongo (see OtpService) because its key comes from the request
// body rather than the connection.
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

    options.AddPolicy(RateLimitPolicies.AuthPerIp, httpContext =>
    {
        var settings = httpContext.RequestServices
            .GetRequiredService<Microsoft.Extensions.Options.IOptions<RateLimitingSettings>>()
            .Value;

        return RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = settings.AuthIpPermitLimit,
                Window = TimeSpan.FromMinutes(settings.AuthIpWindowMinutes),
                QueueLimit = 0,
                AutoReplenishment = true,
            });
    });

    options.OnRejected = async (context, cancellationToken) =>
    {
        context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;

        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
        {
            context.HttpContext.Response.Headers.RetryAfter =
                ((int)retryAfter.TotalSeconds).ToString(CultureInfo.InvariantCulture);
        }

        await context.HttpContext.Response.WriteAsJsonAsync(
            new MessageResponse("Too many requests. Try again later."),
            cancellationToken);
    };
});

builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<ServiceUnavailableExceptionHandler>();

var app = builder.Build();

// ---------------------------------------------------------------------------
// HTTP request pipeline
// ---------------------------------------------------------------------------
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI(options =>
    {
        options.SwaggerEndpoint("/swagger/v1/swagger.json", "Dongi API v1");
        options.RoutePrefix = "swagger";
    });
}

app.UseExceptionHandler();
app.UseRouting();
app.UseCors(CorsSettings.FrontendPolicy);
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();

app.Run();

/// <summary>Entry point exposed so integration tests can use WebApplicationFactory.</summary>
public partial class Program;
