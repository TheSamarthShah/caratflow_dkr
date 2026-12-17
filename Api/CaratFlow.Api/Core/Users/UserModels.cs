using CaratFlow.Api.Common.Data;

namespace CaratFlow.Api.Core.Users;

/// <summary>Row of <c>core.users</c>: the client-DB half of a staff user. The login (password) is in the control DB.</summary>
public sealed class StaffUser : IHasRowVersion
{
    /// <summary>Also the login name and <c>username</c> for users made here (lower-case, locked after create).</summary>
    public string Id { get; set; } = "";
    public long BranchId { get; set; }          // home branch: the default at sign-in
    public string Username { get; set; } = "";
    public string FullName { get; set; } = "";
    public string Role { get; set; } = "";
    public bool IsActive { get; set; } = true;
    public int? RowVersion { get; set; }
}

/// <param name="HasLogin">False = the control-DB login is missing (its write failed): saving the user again creates it.</param>
/// <param name="MustChangePassword">A reset (or new) password that has not been replaced yet.</param>
public sealed record UserListItem(
    string Id,
    string FullName,
    string Role,
    long BranchId,
    string BranchName,
    bool IsActive,
    bool HasLogin,
    bool MustChangePassword);

public sealed record UserDto(
    string Id,
    string FullName,
    string Role,
    long BranchId,
    string BranchName,
    bool IsActive,
    bool HasLogin,
    bool MustChangePassword,
    DateTimeOffset? LastLoginAt,
    int RowVersion);

/// <summary>What the user form saves. <see cref="Id"/> is the login name on add and the key on update.</summary>
public sealed record UserSaveItem(
    string? Id,
    string? FullName,
    string? Role,
    long? BranchId,
    bool? IsActive, // omitted = active on add, unchanged on update
    int? RowVersion);

/// <summary>The control-DB half, shown next to each user.</summary>
internal sealed record LoginInfo(string UserId, bool MustChangePassword, DateTimeOffset? LastLoginAt);

/// <summary>
/// The users save answer: the master fields plus, when this save created the user's login, its temporary
/// password. Shown once by the screen (the server keeps only the hash); null on every other save.
/// </summary>
public sealed record UserSaveResponse(
    IReadOnlyList<string> InsertedKeys,
    IReadOnlyDictionary<string, int> RowVersions,
    string? TemporaryPassword);
