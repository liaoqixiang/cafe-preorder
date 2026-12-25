using Microsoft.AspNetCore.Mvc;

namespace CafePreorder.Api.Infrastructure;

/// <summary>The machine-readable codes in specs/api-contract.md. Clients branch on these, never on message text.</summary>
public static class ErrorCodes
{
    public const string SlotFull = "slot_full";
    public const string SlotClosed = "slot_closed";
    public const string ItemUnavailable = "item_unavailable";
    public const string ValidationFailed = "validation_failed";
    public const string IdempotencyKeyReused = "idempotency_key_reused";
    public const string InvalidTransition = "invalid_transition";
    public const string StaleVersion = "stale_version";
    public const string RateLimited = "rate_limited";
    public const string NotFound = "not_found";
    public const string Unauthorized = "unauthorized";
    public const string InvalidCredentials = "invalid_credentials";
    public const string MethodNotAllowed = "method_not_allowed";
    public const string InternalError = "internal_error";
    public const string CrossOrigin = "cross_origin";

    public static readonly IReadOnlySet<string> All = new HashSet<string>
    {
        SlotFull, SlotClosed, ItemUnavailable, ValidationFailed, IdempotencyKeyReused, InvalidTransition,
        StaleVersion, RateLimited, NotFound, Unauthorized, InvalidCredentials, MethodNotAllowed, InternalError,
        CrossOrigin,
    };

    /// <summary>The code used when a response has an error status but no code was chosen explicitly.</summary>
    public static string ForStatus(int status) => status switch
    {
        400 or 415 or 422 => ValidationFailed,
        401 => Unauthorized,
        404 => NotFound,
        405 => MethodNotAllowed,
        429 => RateLimited,
        _ => InternalError,
    };
}

public static class Problems
{
    public static IResult Create(int status, string code, string title, string? detail = null,
        IDictionary<string, object?>? extensions = null)
    {
        var ext = new Dictionary<string, object?>(extensions ?? new Dictionary<string, object?>()) { ["code"] = code };
        return Results.Problem(statusCode: status, title: title, detail: detail, extensions: ext);
    }

    public static IResult NotFound(string what = "Resource") =>
        Create(404, ErrorCodes.NotFound, $"{what} not found.");

    public static IResult Validation(IDictionary<string, string[]> errors) =>
        Results.ValidationProblem(errors, statusCode: 422, title: "The request is not valid.",
            extensions: new Dictionary<string, object?> { ["code"] = ErrorCodes.ValidationFailed });

    public static IResult Validation(string field, string message) =>
        Validation(new Dictionary<string, string[]> { [field] = [message] });

    /// <summary>Adds code and correlation id to every Problem Details the framework writes, including ours.</summary>
    public static void Customize(ProblemDetailsContext ctx)
    {
        var status = ctx.ProblemDetails.Status ?? ctx.HttpContext.Response.StatusCode;
        if (!ctx.ProblemDetails.Extensions.ContainsKey("code"))
            ctx.ProblemDetails.Extensions["code"] = ErrorCodes.ForStatus(status);
        ctx.ProblemDetails.Extensions["correlationId"] = ctx.HttpContext.TraceIdentifier;
        ctx.ProblemDetails.Extensions.Remove("traceId");
    }
}
