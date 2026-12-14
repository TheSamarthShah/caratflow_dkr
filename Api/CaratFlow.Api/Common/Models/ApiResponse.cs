namespace CaratFlow.Api.Common.Models;

public sealed record ApiMessage(
    string Code,
    string Severity,          // SUCCESS, INFO, WARNING, ERROR
    string DisplayType,       // TOAST, DIALOG, INLINE, BANNER
    string? Title,
    string Text,
    string? Field = null,
    IReadOnlyDictionary<string, object?>? Params = null);

public sealed record PaginationMeta(
    int Page,
    int PageSize,
    long TotalCount,
    int TotalPages);

public sealed record ApiResponse<T>
{
    public bool Success { get; init; }
    public T? Data { get; init; }
    public List<ApiMessage> Messages { get; init; } = [];
    public PaginationMeta? Pagination { get; init; }
    public string TraceId { get; init; } = string.Empty;
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;

    public static ApiResponse<T> Ok(
        T data,
        string traceId,
        ApiMessage? message = null,
        PaginationMeta? pagination = null) => new()
        {
            Success = true,
            Data = data,
            Messages = message is null ? [] : [message],
            Pagination = pagination,
            TraceId = traceId
        };

    public static ApiResponse<T> Fail(
    string traceId,
    params ApiMessage[] messages) => new()
    {
        Success = false,
        Data = default,
        Messages = [.. messages],
        TraceId = traceId
    };
}
public sealed class SaveObj<T>
{
    public List<T> Add { get; init; } = [];
    public List<T> Update { get; init; } = [];
    public List<T> Delete { get; init; } = [];

    public bool HasChanges => Add.Count > 0 || Update.Count > 0 || Delete.Count > 0;
    public int TotalCount => Add.Count + Update.Count + Delete.Count;
}