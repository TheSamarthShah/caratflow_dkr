using System.Diagnostics.CodeAnalysis;

namespace CaratFlow.Api.Common.Exceptions;

public sealed record AppErrorDetail(
    string MessageCode,
    IReadOnlyDictionary<string, object?>? Parameters = null,
    string? Field = null);

public sealed class AppException : Exception
{
    public int StatusCode { get; }
    public IReadOnlyList<AppErrorDetail> Errors { get; }

    public AppException(
        string messageCode,
        int statusCode,
        IReadOnlyDictionary<string, object?>? parameters = null,
        string? field = null,
        Exception? innerException = null)
        : base(messageCode, innerException)
    {
        StatusCode = statusCode;
        Errors = [new AppErrorDetail(messageCode, parameters, field)];
    }

    public AppException(
        IEnumerable<AppErrorDetail> errors,
        int statusCode = StatusCodes.Status422UnprocessableEntity,
        Exception? innerException = null)
        : base("Multiple validation or business rule errors occurred.", innerException)
    {
        StatusCode = statusCode;
        Errors = [.. errors];
    }
}

public static class AppErrors
{
    [DoesNotReturn]
    public static void NotFound(string code, object? parameters = null) =>
        throw new AppException(code, StatusCodes.Status404NotFound, ToDict(parameters));

    [DoesNotReturn]
    public static void Conflict(string code, object? parameters = null, Exception? inner = null) =>
        throw new AppException(code, StatusCodes.Status409Conflict, ToDict(parameters), innerException: inner);

    [DoesNotReturn]
    public static void BusinessRule(string code, object? parameters = null, string? field = null) =>
        throw new AppException(code, StatusCodes.Status422UnprocessableEntity, ToDict(parameters), field);

    [DoesNotReturn]
    public static void Validation(string code, string? field = null, object? parameters = null) =>
        throw new AppException(code, StatusCodes.Status422UnprocessableEntity, ToDict(parameters), field);

    [DoesNotReturn]
    public static void ValidationMany(IEnumerable<AppErrorDetail> errors) =>
        throw new AppException(errors, StatusCodes.Status422UnprocessableEntity);

    [DoesNotReturn]
    public static void Unauthorized(string code = "UNAUTHORIZED") =>
        throw new AppException(code, StatusCodes.Status401Unauthorized);

    [DoesNotReturn]
    public static void Forbidden(string code = "FORBIDDEN", object? parameters = null, string? field = null) =>
        throw new AppException(code, StatusCodes.Status403Forbidden, ToDict(parameters), field);

    public static AppErrorDetail Detail(string code, string? field = null, object? parameters = null) =>
        new(code, ToDict(parameters), field);

    private static IReadOnlyDictionary<string, object?>? ToDict(object? obj)
    {
        if (obj is null) return null;
        if (obj is IReadOnlyDictionary<string, object?> dict) return dict;

        return obj.GetType()
            .GetProperties()
            .ToDictionary(p => p.Name, p => p.GetValue(obj));
    }
}