namespace Flowshop.BuildingBlocks.Persistence;

/// <summary>SQL for migrations. Every new store-owned table must get <see cref="EnableForTable"/>.</summary>
public static class RowLevelSecurity
{
    public const string AppRole = "flowshop_app";

    /// <summary>
    /// Turns on Postgres row-level security for a store-owned table: the app role only sees and writes rows
    /// whose TenantId equals the connection's app.tenant_id (set by TenantSessionInterceptor). No store set → no rows.
    /// FORCE makes it apply even to the table owner.
    /// </summary>
    public static string EnableForTable(string schema, string table) => $$"""
        ALTER TABLE {{schema}}.{{table}} ENABLE ROW LEVEL SECURITY;
        ALTER TABLE {{schema}}.{{table}} FORCE ROW LEVEL SECURITY;
        CREATE POLICY tenant_isolation ON {{schema}}.{{table}}
            USING ("TenantId" = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
            WITH CHECK ("TenantId" = NULLIF(current_setting('app.tenant_id', true), '')::uuid);
        {{GrantToApp(schema, table)}}
        """;

    /// <summary>Lets the app role use a table (for platform-level tables that are not store-owned, e.g. outboxes).</summary>
    public static string GrantToApp(string schema, string table) => $$"""
        DO $$
        BEGIN
            IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = '{{AppRole}}') THEN
                GRANT USAGE ON SCHEMA {{schema}} TO {{AppRole}};
                GRANT SELECT, INSERT, UPDATE, DELETE ON {{schema}}.{{table}} TO {{AppRole}};
            END IF;
        END $$;
        """;
}
