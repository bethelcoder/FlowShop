namespace Commerce.BuildingBlocks.Tenancy;

/// <summary>
/// The store (tenant) the current request is acting for. Scoped per request.
/// Set once by a resolution middleware (host name on the storefront, auth claims on the platform API).
/// </summary>
public interface ITenantContext
{
    Guid? TenantId { get; }
    bool HasTenant => TenantId.HasValue;

    /// <summary>Returns the tenant id or throws: use in code that must never run without a store.</summary>
    Guid RequireTenantId() =>
        TenantId ?? throw new InvalidOperationException("No store (tenant) is set for this request.");
}

public sealed class TenantContext : ITenantContext
{
    public Guid? TenantId { get; private set; }

    public void SetTenant(Guid tenantId)
    {
        if (TenantId.HasValue && TenantId.Value != tenantId)
            throw new InvalidOperationException("The tenant for this request is already set and cannot change.");
        TenantId = tenantId;
    }
}
