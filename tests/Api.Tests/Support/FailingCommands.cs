using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Api.Tests.Support;

/// <summary>
/// Makes the database fail when a command containing the given SQL fragment runs, as if the server had dropped the
/// connection at that point. Used to prove that writes which belong together are rolled back together.
/// </summary>
public sealed class FailingCommands : DbCommandInterceptor
{
    public string? FailWhenSqlContains { get; set; }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
        CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken ct = default)
    {
        Check(command);
        return base.ReaderExecutingAsync(command, eventData, result, ct);
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
        CommandEventData eventData, InterceptionResult<int> result, CancellationToken ct = default)
    {
        Check(command);
        return base.NonQueryExecutingAsync(command, eventData, result, ct);
    }

    private void Check(DbCommand command)
    {
        if (FailWhenSqlContains is { } fragment && command.CommandText.Contains(fragment, StringComparison.Ordinal))
            throw new InvalidOperationException($"Injected failure on a command containing {fragment}.");
    }
}
