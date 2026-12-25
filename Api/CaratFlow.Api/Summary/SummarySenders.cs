namespace CaratFlow.Api.Summary;

/// <summary>One message on its way. A class whose ToString names no phone, so a careless log line can't write it.</summary>
public sealed class OutgoingSummary(Guid key, string phone, string body)
{
    /// <summary>Stays the same on every try: how a message is recognised after a crash.</summary>
    public Guid Key { get; } = key;
    public string Phone { get; } = phone;
    public string Body { get; } = body;
    public override string ToString() => $"summary message {Key}";
}

/// <param name="Error">A short code (capitals, digits, underscore), never the provider's own text: that may name the phone.</param>
public sealed record SendResult(SendState State, string? Error = null);

public enum SendState
{
    /// <summary>It is on its way to the owner.</summary>
    Sent,
    /// <summary>It surely was NOT sent: trying again is safe.</summary>
    NotSent,
    /// <summary>Nobody can tell. Never tried again: a missing message is better than the same one twice.</summary>
    Unknown,
}

/// <summary>
/// The way out (D23). A real WhatsApp sender comes later and must also refuse a phone the owner has not proven to be theirs
/// (a code sent to it): today it is only typed twice.
/// </summary>
public interface ISummarySender
{
    /// <summary>False: this server can't send, so the owner can't switch sending on.</summary>
    bool CanSend { get; }

    /// <summary>Sends once. An exception means "nobody can tell": <see cref="FindAsync"/> is then asked.</summary>
    Task<SendResult> SendAsync(OutgoingSummary message, CancellationToken ct);

    /// <summary>What became of a try that never reported back (the API stopped in the middle).</summary>
    Task<SendState> FindAsync(Guid key, CancellationToken ct);
}

/// <summary>Sends nothing.</summary>
public sealed class OffSummarySender : ISummarySender
{
    public bool CanSend => false;
    public Task<SendResult> SendAsync(OutgoingSummary message, CancellationToken ct) => Task.FromResult(new SendResult(SendState.NotSent, "SENDER_OFF"));
    public Task<SendState> FindAsync(Guid key, CancellationToken ct) => Task.FromResult(SendState.Unknown);
}

/// <summary>
/// Development and tests: one file per message, named by its key, holding the text and no phone number. A file written before
/// is never written again, so this sender can always tell what became of a message.
/// </summary>
public sealed class FolderSummarySender(string folder) : ISummarySender
{
    public bool CanSend => true;

    private string FileOf(Guid key) => Path.Combine(folder, $"{key:N}.txt");

    public async Task<SendResult> SendAsync(OutgoingSummary message, CancellationToken ct)
    {
        var file = FileOf(message.Key);
        if (File.Exists(file)) return new(SendState.Sent);
        try
        {
            Directory.CreateDirectory(folder);
            // Written beside it and then renamed: a half-written file never looks like a sent message.
            var half = file + ".part";
            await File.WriteAllTextAsync(half, message.Body, ct);
            File.Move(half, file, overwrite: false);
            return new(SendState.Sent);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return File.Exists(file) ? new(SendState.Sent) : new(SendState.NotSent, "FOLDER_NOT_WRITABLE");
        }
    }

    public Task<SendState> FindAsync(Guid key, CancellationToken ct) =>
        Task.FromResult(File.Exists(FileOf(key)) ? SendState.Sent : SendState.NotSent);
}
