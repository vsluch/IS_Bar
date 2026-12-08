using Npgsql;
using PasswordHash = BCrypt.Net.BCrypt;

namespace IS_Bar.Settings;

internal enum PasswordChangeResult
{
    Changed,
    IncorrectCurrentPassword,
    AccountChanged
}

internal sealed class PasswordService(string connectionString, int userId, int menuItemId)
{
    private const string MayChangePassword = """
        EXISTS (
            SELECT 1
            FROM public.effective_user_permissions p
            JOIN public.menu_app_items m ON m.id = p.menu_app_item_id
            WHERE p.user_id = @userId AND p.menu_app_item_id = @menuId AND p.r AND p.e
              AND m.dll_name = 'IS_Bar.Settings.dll' AND m.function_name = 'ChangePassword'
        )
        """;

    internal async Task<string?> GetLoginAsync()
    {
        string sql = $"""
            SELECT login FROM public.users WHERE id = @userId AND {MayChangePassword}
            """;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = CreateCommand(connection, sql);
        return (string?)await command.ExecuteScalarAsync();
    }

    internal async Task<PasswordChangeResult> ChangeAsync(
        string currentPassword, string newPassword, CancellationToken cancellationToken)
    {
        string select = $"""
            SELECT password_hash FROM public.users WHERE id = @userId AND {MayChangePassword}
            """;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);

        string? existingHash;
        await using (var read = CreateCommand(connection, select))
            existingHash = (string?)await read.ExecuteScalarAsync(cancellationToken);

        if (existingHash is null)
            return PasswordChangeResult.AccountChanged;

        string? newHash = await Task.Run(
            () => PasswordHash.Verify(currentPassword, existingHash)
                ? PasswordHash.HashPassword(newPassword)
                : null,
            cancellationToken);

        if (newHash is null)
            return PasswordChangeResult.IncorrectCurrentPassword;

        string update = $"""
            UPDATE public.users SET password_hash = @newHash
            WHERE id = @userId AND password_hash = @oldHash AND {MayChangePassword}
            """;
        await using var save = CreateCommand(connection, update);
        save.Parameters.AddWithValue("newHash", newHash);
        save.Parameters.AddWithValue("oldHash", existingHash);
        return await save.ExecuteNonQueryAsync(cancellationToken) == 1
            ? PasswordChangeResult.Changed
            : PasswordChangeResult.AccountChanged;
    }

    private NpgsqlCommand CreateCommand(NpgsqlConnection connection, string sql)
    {
        var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("userId", userId);
        command.Parameters.AddWithValue("menuId", menuItemId);
        return command;
    }
}
