-- Creates the read-only login MCP servers use. The app runs this at startup when Mcp__ReaderPassword is set;
-- run it yourself (as the database owner) if the app's database user can't create roles.
-- Change the password first.

do $$
begin
    if not exists (select 1 from pg_roles where rolname = 'mcp_reader') then
        create role mcp_reader login password 'change-me';
    else
        alter role mcp_reader login password 'change-me';
    end if;
    execute format('grant connect on database %I to mcp_reader', current_database());
end $$;
alter role mcp_reader set default_transaction_read_only = on;
grant usage on schema public to mcp_reader;
grant select on all tables in schema public to mcp_reader;
revoke select on public.staff_users from mcp_reader;
grant select (id, name, email, job, created_at) on public.staff_users to mcp_reader;
grant execute on function public.check_login(text, text) to mcp_reader;
