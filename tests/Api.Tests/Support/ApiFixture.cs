using System.Collections.Concurrent;
using CafePreorder.Api.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Testcontainers.PostgreSql;

namespace Api.Tests.Support;

/// <summary>
/// One real PostgreSQL container for the whole test run. The in-memory provider and SQLite are not used: row locks,
/// constraints and concurrency behave differently there, and those are what these tests are about.
/// Each test makes its own shops with unique slugs, so tests do not need to clean up after each other.
/// </summary>
public sealed class ApiFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db = new PostgreSqlBuilder("postgres:16-alpine")
        .Build();

    public ApiFactory Factory { get; private set; } = null!;
    public string ConnectionString => _db.GetConnectionString();

    public async Task InitializeAsync()
    {
        await _db.StartAsync();
        Factory = new ApiFactory(ConnectionString);
        await using var scope = Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        await Factory.DisposeAsync();
        await _db.DisposeAsync();
    }
}

[CollectionDefinition(Name)]
public sealed class ApiCollection : ICollectionFixture<ApiFixture>
{
    public const string Name = "api";
}

public sealed class ApiFactory(string connectionString, IDictionary<string, string?>? settings = null,
    Action<IServiceCollection>? services = null)
    : WebApplicationFactory<Program>
{
    public ManualClock Clock { get; } = new();
    public LogCapture Logs { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Default", connectionString);
        builder.UseSetting("Outbox:Enabled", "false"); // Tests run the dispatcher by hand.
        builder.UseSetting("RateLimiting:OrdersPerMinute", "100000");
        builder.UseSetting("RateLimiting:LoginsPerMinute", "100000");
        builder.UseSetting("Auth:AllowInsecureCookie", "true"); // the test server is plain HTTP
        builder.UseSetting("Seed:Demo", "false");
        builder.UseSetting("Database:MigrateOnStartup", "false");
        foreach (var (key, value) in settings ?? new Dictionary<string, string?>())
            builder.UseSetting(key, value);

        builder.ConfigureLogging(l => l.AddProvider(Logs));
        builder.ConfigureTestServices(s =>
        {
            s.RemoveAll<TimeProvider>();
            s.AddSingleton<TimeProvider>(Clock);
            services?.Invoke(s);
        });
    }
}

/// <summary>A clock the test moves by hand. Nothing in a test depends on the real time of day.</summary>
public sealed class ManualClock : TimeProvider
{
    private DateTimeOffset _now = new(2027, 3, 10, 19, 0, 0, TimeSpan.Zero); // 08:00 NZDT, 11 March 2027

    public override DateTimeOffset GetUtcNow() => _now;
    public void Set(DateTimeOffset utc) => _now = utc.ToUniversalTime();
    public void Advance(TimeSpan by) => _now += by;

    /// <summary>Sets the clock to a wall-clock time in Auckland.</summary>
    public void SetAuckland(DateTime local) =>
        _now = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified),
            TimeZoneInfo.FindSystemTimeZoneById("Pacific/Auckland"));
}

/// <summary>Captures log lines with their scopes, so a test can check what was logged for a request.</summary>
public sealed class LogCapture : ILoggerProvider, ISupportExternalScope
{
    private IExternalScopeProvider _scopes = new LoggerExternalScopeProvider();
    public ConcurrentQueue<(string Category, string Message, IReadOnlyDictionary<string, object?> Scope)> Entries { get; } = new();

    public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);
    public void SetScopeProvider(IExternalScopeProvider scopeProvider) => _scopes = scopeProvider;
    public void Dispose() { }

    private sealed class Logger(LogCapture owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => owner._scopes.Push(state);
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var scope = new Dictionary<string, object?>();
            owner._scopes.ForEachScope((s, acc) =>
            {
                if (s is IEnumerable<KeyValuePair<string, object>> pairs)
                    foreach (var (k, v) in pairs) acc[k] = v;
            }, scope);
            owner.Entries.Enqueue((category, formatter(state, exception), scope));
        }
    }
}
