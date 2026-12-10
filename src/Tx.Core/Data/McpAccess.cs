using System.Text.RegularExpressions;

namespace Tx.Core.Data;

/// <summary>
/// Creates (or updates) the read-only PostgreSQL login that MCP servers use.
/// It can read every sample-data table and call check_login(), but cannot change anything,
/// cannot read staff password columns, and cannot see the app schema.
/// The SQL names the default schemas; run it through <see cref="SchemaDb"/> for a custom one.
/// </summary>
public static partial class McpAccess
{
    [GeneratedRegex("^[a-z_][a-z0-9_]{0,62}$")]
    private static partial Regex RoleName();

    public static string BuildSql(string role, string password)
    {
        if (!RoleName().IsMatch(role))
        {
            throw new ArgumentException("The MCP role name must be lowercase letters, digits and underscores.", nameof(role));
        }
        var pw = "'" + password.Replace("'", "''") + "'";
        return $"""
            do $$
            begin
                if not exists (select 1 from pg_roles where rolname = '{role}') then
                    create role {role} login password {pw};
                else
                    alter role {role} login password {pw};
                end if;
                execute format('grant connect on database %I to {role}', current_database());
            end $$;
            alter role {role} set default_transaction_read_only = on;
            grant usage on schema public to {role};
            grant select on all tables in schema public to {role};
            revoke select on public.staff_users from {role};
            grant select (id, name, email, job, created_at) on public.staff_users to {role};
            grant execute on function public.check_login(text, text) to {role};
            """;
    }

    public static Task EnsureAsync(IDb db, string role, string password, CancellationToken ct = default)
        => db.ExecuteAsync(BuildSql(role, password), null, ct);
}
