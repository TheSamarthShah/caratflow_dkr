/*public static Task SetAuditUserAsync(
    this IDbConnection conn,
    string userId,
    IDbTransaction tx,
    CancellationToken ct = default)
{
    const string sql = "SELECT set_config('app.current_user_id', @UserId, true);";
    return conn.ExecuteAsync(new CommandDefinition(
        sql,
        new { UserId = userId },
        transaction: tx,
        cancellationToken: ct));
}*/