namespace CaratFlow.Api.Common.Models;

/// <summary>
/// A message parameter that lists other messages by code, typically field labels. <c>MessageService</c> turns it into
/// their captions in the user's language, joined by ", ".
/// </summary>
public sealed record MessageKeys(IReadOnlyList<string> Codes);
