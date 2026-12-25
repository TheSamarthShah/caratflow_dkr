namespace CaratFlow.Api.Summary;

/// <summary>The optional <c>Summary</c> config section (D23).</summary>
public sealed class SummaryOptions
{
    public const string Section = "Summary";

    /// <summary>Write (and send) summaries in the background. The tests switch it off and run the job themselves.</summary>
    public bool Worker { get; set; } = true;

    /// <summary><c>off</c> (default) or <c>folder</c>. There is no WhatsApp connection yet (docs/whatsapp-options.md).</summary>
    public string Sender { get; set; } = "off";

    /// <summary>Where <c>folder</c> writes one text file per message.</summary>
    public string? Folder { get; set; }

    /// <summary>Checked at startup: the folder is for tests and development, so nobody runs a shop on it by mistake.</summary>
    public ISummarySender CreateSender(IHostEnvironment environment)
    {
        switch (Sender.Trim().ToLowerInvariant())
        {
            case "off":
                return new OffSummarySender();
            case "folder":
                if (!environment.IsDevelopment() && !environment.IsEnvironment("Testing"))
                    throw new InvalidOperationException("Summary:Sender=folder is for Development and tests only. Use Summary:Sender=off.");
                if (string.IsNullOrWhiteSpace(Folder))
                    throw new InvalidOperationException("Summary:Sender=folder needs Summary:Folder, the folder to write to.");
                return new FolderSummarySender(Folder);
            default:
                throw new InvalidOperationException("Summary:Sender must be 'off' or 'folder'.");
        }
    }
}
