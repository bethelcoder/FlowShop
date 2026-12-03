using Flowshop.BuildingBlocks.Tenancy;
using Flowshop.Modules.Catalog.Application;
using Flowshop.Modules.Catalog.Contracts;
using Flowshop.Modules.Catalog.Persistence;
using Flowshop.Modules.Payments.Application;
using Flowshop.Modules.Payments.Contracts;
using Flowshop.Modules.Payments.Domain;
using Flowshop.Modules.Payments.Persistence;
using Flowshop.Modules.Shipping.Application;
using Flowshop.Modules.Shipping.Contracts;
using Flowshop.Modules.Shipping.Domain;
using Flowshop.Modules.Shipping.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Flowshop.DatabaseTests;

/// <summary>
/// The database itself keeps stores apart, even if application code forgets to filter
/// (simulated with IgnoreQueryFilters and raw SQL).
/// </summary>
[Collection(DatabaseCollection.Name)]
public class RowLevelSecurityTests(PostgresFixture db)
{
    private static readonly string[] Tables = ["catalog.products", "payments.payment_methods", "shipping.delivery_methods"];
    public static TheoryData<string> StoreOwnedTables => new(Tables);

    [Fact]
    public async Task Every_table_with_a_TenantId_has_forced_row_level_security()
    {
        // Guards the future too: a new store-owned table without a policy fails this test.
        await using var conn = new NpgsqlConnection(db.AdminConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("""
            SELECT c.table_schema || '.' || c.table_name, k.relrowsecurity, k.relforcerowsecurity,
                   EXISTS (SELECT 1 FROM pg_policies p WHERE p.schemaname = c.table_schema AND p.tablename = c.table_name)
            FROM information_schema.columns c
            JOIN pg_class k ON k.relname = c.table_name
            JOIN pg_namespace n ON n.oid = k.relnamespace AND n.nspname = c.table_schema
            WHERE c.column_name = 'TenantId' AND k.relkind = 'r'
            """, conn);
        var tables = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var table = reader.GetString(0);
            tables.Add(table);
            Assert.True(reader.GetBoolean(1) && reader.GetBoolean(2) && reader.GetBoolean(3), $"{table} is missing forced row-level security");
        }
        Assert.Superset(Tables.ToHashSet(), tables.ToHashSet());
    }

    [Fact]
    public async Task A_store_never_sees_another_stores_rows_even_without_EF_filters()
    {
        var storeA = Guid.NewGuid();
        var storeB = Guid.NewGuid();
        await SeedStore(storeA);

        await using (var scope = ScopeFor(storeA))
        {
            Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<CatalogDbContext>().Products.IgnoreQueryFilters().CountAsync(p => p.TenantId == storeA));
        }

        await using (var scope = ScopeFor(storeB))
        {
            var sp = scope.ServiceProvider;
            // IgnoreQueryFilters = "a developer forgot the filter". Postgres still hides store A's rows.
            Assert.Equal(0, await sp.GetRequiredService<CatalogDbContext>().Products.IgnoreQueryFilters().CountAsync(p => p.TenantId == storeA));
            Assert.Equal(0, await sp.GetRequiredService<PaymentsDbContext>().PaymentMethods.IgnoreQueryFilters().CountAsync(p => p.TenantId == storeA));
            Assert.Equal(0, await sp.GetRequiredService<ShippingDbContext>().DeliveryMethods.IgnoreQueryFilters().CountAsync(p => p.TenantId == storeA));
        }
    }

    [Theory]
    [MemberData(nameof(StoreOwnedTables))]
    public async Task Raw_sql_as_the_app_user_only_sees_the_current_store(string table)
    {
        var storeA = Guid.NewGuid();
        await SeedStore(storeA);

        Assert.True(await CountAs(storeA, table, storeA) >= 1);
        Assert.Equal(0, await CountAs(Guid.NewGuid(), table, storeA));
        Assert.Equal(0, await CountAs(null, table, storeA)); // no store chosen → nothing
    }

    [Theory]
    [MemberData(nameof(StoreOwnedTables))]
    public async Task Rows_cannot_be_moved_into_another_store(string table)
    {
        var storeA = Guid.NewGuid();
        await SeedStore(storeA);

        await using var conn = await AppConnection(storeA);
        await using var cmd = new NpgsqlCommand($"""UPDATE {table} SET "TenantId" = @other WHERE "TenantId" = @mine""", conn);
        cmd.Parameters.AddWithValue("other", Guid.NewGuid());
        cmd.Parameters.AddWithValue("mine", storeA);
        var error = await Assert.ThrowsAsync<PostgresException>(() => cmd.ExecuteNonQueryAsync());
        Assert.Contains("row-level security", error.MessageText);
    }

    [Fact]
    public async Task Another_stores_rows_cannot_be_deleted_or_updated()
    {
        var storeA = Guid.NewGuid();
        await SeedStore(storeA);

        await using (var conn = await AppConnection(Guid.NewGuid()))
        {
            await using var delete = new NpgsqlCommand("""DELETE FROM catalog.products WHERE "TenantId" = @a""", conn);
            delete.Parameters.AddWithValue("a", storeA);
            Assert.Equal(0, await delete.ExecuteNonQueryAsync());
            await using var update = new NpgsqlCommand("""UPDATE catalog.products SET "Title" = 'pwned' WHERE "TenantId" = @a""", conn);
            update.Parameters.AddWithValue("a", storeA);
            Assert.Equal(0, await update.ExecuteNonQueryAsync());
        }
        Assert.Equal(1, await CountAs(storeA, "catalog.products", storeA));
    }

    [Fact]
    public async Task Payment_secrets_are_stored_encrypted()
    {
        var store = Guid.NewGuid();
        await using (var scope = ScopeFor(store))
        {
            var (method, errors) = await scope.ServiceProvider.GetRequiredService<PaymentMethodService>().ConnectAsync(PaymentProvider.Yoco,
                new ConnectPaymentRequest(new() { ["secret_key"] = "sk_test_supersecretvalue1234" }));
            Assert.Empty(errors);
            Assert.NotNull(method);
        }

        await using var conn = await AppConnection(store);
        await using var cmd = new NpgsqlCommand("SELECT row_to_json(m)::text FROM payments.payment_methods m", conn);
        var row = (string)(await cmd.ExecuteScalarAsync())!;
        Assert.DoesNotContain("supersecretvalue", row);

        await using (var scope = ScopeFor(store))
        {
            var credentials = await scope.ServiceProvider.GetRequiredService<PaymentMethodService>().GetCredentialsAsync(PaymentProvider.Yoco);
            Assert.Equal("sk_test_supersecretvalue1234", credentials!["secret_key"]);
        }
    }

    // ---- helpers ----

    private AsyncServiceScope ScopeFor(Guid store)
    {
        var scope = db.App.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().SetTenant(store);
        return scope;
    }

    private async Task SeedStore(Guid store)
    {
        await using var scope = ScopeFor(store);
        var sp = scope.ServiceProvider;
        await sp.GetRequiredService<ProductService>().CreateAsync(new CreateProductRequest("Veldskoen", 79_900, null, null, null));
        var (payment, payErrors) = await sp.GetRequiredService<PaymentMethodService>().ConnectAsync(PaymentProvider.BankTransfer,
            new ConnectPaymentRequest(new() { ["bank_name"] = "Capitec", ["account_holder"] = "Test", ["account_number"] = "1234567890", ["branch_code"] = "470010" }));
        Assert.True(payment is not null, string.Join("; ", payErrors));
        var (delivery, deliveryErrors) = await sp.GetRequiredService<DeliveryMethodService>().SaveAsync(null,
            new SaveDeliveryMethodRequest(DeliveryKind.Courier, "Courier", 9_900));
        Assert.True(delivery is not null, string.Join("; ", deliveryErrors));
    }

    private async Task<NpgsqlConnection> AppConnection(Guid? store)
    {
        var conn = new NpgsqlConnection(db.AppConnectionString);
        await conn.OpenAsync();
        if (store is { } id)
        {
            await using var set = new NpgsqlCommand("SELECT set_config('app.tenant_id', @id, false)", conn);
            set.Parameters.AddWithValue("id", id.ToString());
            await set.ExecuteNonQueryAsync();
        }
        return conn;
    }

    private async Task<long> CountAs(Guid? store, string table, Guid owner)
    {
        await using var conn = await AppConnection(store);
        await using var cmd = new NpgsqlCommand($"""SELECT count(*) FROM {table} WHERE "TenantId" = @owner""", conn);
        cmd.Parameters.AddWithValue("owner", owner);
        return (long)(await cmd.ExecuteScalarAsync())!;
    }
}
