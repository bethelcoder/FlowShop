namespace Flowshop.BuildingBlocks.Persistence;

/// <summary>
/// Marks an entity that belongs to exactly one store. Module DbContexts apply a query filter
/// on TenantId and stamp it on insert; Postgres row-level security is the backstop.
/// </summary>
public interface ITenantOwned
{
    Guid TenantId { get; set; }
}
