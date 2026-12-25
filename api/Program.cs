using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using CafePreorder.Api.Data;
using CafePreorder.Api.Features;
using CafePreorder.Api.Infrastructure;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;

builder.Logging.AddJsonConsole(o => o.IncludeScopes = true);

builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddProblemDetails(o => o.CustomizeProblemDetails = Problems.Customize);

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<TenantContext>();
builder.Services.AddDbContext<AppDbContext>(o =>
    o.UseNpgsql(config.GetConnectionString("Default")
                ?? throw new InvalidOperationException("ConnectionStrings:Default is not set.")));
builder.Services.AddScoped<SlotService>();
builder.Services.AddScoped<OrderService>();
builder.Services.AddScoped<StaffOrderService>();
builder.Services.AddScoped<OutboxDispatcher>();
builder.Services.AddScoped<INotificationSender, LoggedNotificationSender>();
builder.Services.AddSingleton<BoardNotifier>();
if (config.GetValue("Outbox:Enabled", true))
    builder.Services.AddHostedService<OutboxWorker>();

builder.Services.AddSignalR().AddJsonProtocol(o => o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter()));

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(o =>
    {
        o.Cookie.Name = "cafe_staff";
        o.Cookie.HttpOnly = true;
        // Strict: the cookie is never sent on a cross-site request. Not enough on its own on a shared hosting
        // domain, so SameOriginMiddleware also checks Origin.
        o.Cookie.SameSite = SameSiteMode.Strict;
        // Always Secure, whatever the API sees: behind nginx it is reached over plain HTTP inside Azure, and a
        // policy that follows the request would depend on a forwarded header. Local HTTP opts out explicitly.
        o.Cookie.SecurePolicy = config.GetValue("Auth:AllowInsecureCookie", false)
            ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
        o.ExpireTimeSpan = TimeSpan.FromHours(12);
        o.SlidingExpiration = true;
        // An API answers 401, it does not redirect to a login page.
        o.Events.OnRedirectToLogin = ctx => WriteProblem(ctx.HttpContext, 401, ErrorCodes.Unauthorized, "Sign in as staff first.");
        o.Events.OnRedirectToAccessDenied = ctx => WriteProblem(ctx.HttpContext, 401, ErrorCodes.Unauthorized, "Sign in as staff first.");
    });
builder.Services.AddAuthorization();

builder.Services.AddRateLimiter(o =>
{
    o.AddPolicy(Endpoints.OrdersRateLimit, http => RateLimitPartition.GetFixedWindowLimiter(
        http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = config.GetValue("RateLimiting:OrdersPerMinute", 10),
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
        }));
    o.AddPolicy(Endpoints.LoginRateLimit, http => RateLimitPartition.GetFixedWindowLimiter(
        http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = config.GetValue("RateLimiting:LoginsPerMinute", 10),
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
        }));
    o.OnRejected = async (ctx, ct) =>
    {
        var retryAfter = ctx.Lease.TryGetMetadata(MetadataName.RetryAfter, out var wait) ? wait : TimeSpan.FromMinutes(1);
        ctx.HttpContext.Response.Headers.RetryAfter = ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString();
        await WriteProblem(ctx.HttpContext, 429, ErrorCodes.RateLimited, "Too many requests from this address. Try again shortly.");
    };
});

builder.Services.AddHealthChecks().AddCheck<DatabaseHealthCheck>("database", tags: ["ready"]);

builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    // Behind nginx, the client address arrives in a forwarded header. On Azure, nginx writes the address it
    // trusts into X-Client-IP, because by then X-Forwarded-For also lists the proxies in between, and the rate
    // limiter must partition by the real client, not by the proxy.
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    o.ForwardedForHeaderName = config["ForwardedHeaders:ForHeaderName"] ?? "X-Forwarded-For";
    o.KnownIPNetworks.Clear();
    o.KnownProxies.Clear();
    o.ForwardLimit = 1;
});

var app = builder.Build();

app.UseForwardedHeaders();
app.UseMiddleware<CorrelationIdMiddleware>();
app.UseMiddleware<SameOriginMiddleware>();
app.UseExceptionHandler(errorApp => errorApp.Run(async http =>
{
    var error = http.Features.Get<IExceptionHandlerFeature>()?.Error;
    if (error is BadHttpRequestException bad)
    {
        await WriteProblem(http, bad.StatusCode, ErrorCodes.ForStatus(bad.StatusCode), "The request could not be read.");
        return;
    }
    http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Errors")
        .LogError(error, "Unhandled exception for {Method} {Path}", http.Request.Method, http.Request.Path.Value);
    // No stack trace or database message reaches the client.
    await WriteProblem(http, 500, ErrorCodes.InternalError, "Something went wrong on our side.");
}));
app.UseStatusCodePages(async ctx =>
{
    var http = ctx.HttpContext;
    await WriteProblem(http, http.Response.StatusCode, ErrorCodes.ForStatus(http.Response.StatusCode),
        ReasonPhrase(http.Response.StatusCode));
});

app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

app.MapHealthChecks("/healthz", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/readyz", new HealthCheckOptions { Predicate = c => c.Tags.Contains("ready") });
app.MapApi();

if (config.GetValue("Database:MigrateOnStartup", false))
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.MigrateAsync();
}
if (config.GetValue("Seed:Demo", false))
    await Seeder.SeedAsync(app.Services, config, app.Logger);

app.Run();

static Task WriteProblem(HttpContext http, int status, string code, string title)
{
    http.Response.StatusCode = status;
    return http.RequestServices.GetRequiredService<IProblemDetailsService>().WriteAsync(new ProblemDetailsContext
    {
        HttpContext = http,
        ProblemDetails = { Status = status, Title = title, Extensions = { ["code"] = code } },
    }).AsTask();
}

static string ReasonPhrase(int status) =>
    Microsoft.AspNetCore.WebUtilities.ReasonPhrases.GetReasonPhrase(status) is { Length: > 0 } p ? p : "Error";

public partial class Program;
