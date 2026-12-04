using Flowshop.Modules.Catalog.Contracts;
using Flowshop.Modules.Catalog.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Flowshop.Modules.Catalog.Application;

/// <summary>
/// Stock for checkout. Reserving is one conditional UPDATE per line ("take 2 if at least 2 are left"),
/// all in one transaction, so two shoppers can never both buy the last item.
/// </summary>
public sealed class InventoryService(CatalogDbContext db)
{
    public async Task<(bool Reserved, Guid? OutOfStockVariant)> ReserveAsync(IReadOnlyList<StockLine> lines, CancellationToken ct = default)
    {
        if (!db.Database.IsRelational()) return await ApplyTrackedAsync(lines, -1, ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Same order every time: two checkouts taking the same items can't deadlock.
        foreach (var line in lines.Where(l => l.Quantity > 0).OrderBy(l => l.VariantId))
        {
            var exists = await db.Variants.AnyAsync(v => v.Id == line.VariantId, ct);
            if (!exists) return (false, line.VariantId);

            var updated = await db.Variants
                .Where(v => v.Id == line.VariantId && (!v.TrackInventory || v.InventoryQuantity >= line.Quantity))
                .ExecuteUpdateAsync(s => s.SetProperty(v => v.InventoryQuantity, v => v.TrackInventory ? v.InventoryQuantity - line.Quantity : v.InventoryQuantity), ct);
            if (updated == 0)
            {
                await transaction.RollbackAsync(ct);
                return (false, line.VariantId);
            }
        }
        await transaction.CommitAsync(ct);
        return (true, null);
    }

    /// <summary>Puts reserved stock back (order cancelled or never paid). Variants deleted since are skipped.</summary>
    public async Task ReleaseAsync(IReadOnlyList<StockLine> lines, CancellationToken ct = default)
    {
        if (!db.Database.IsRelational()) { await ApplyTrackedAsync(lines, +1, ct); return; }
        foreach (var line in lines.Where(l => l.Quantity > 0))
            await db.Variants
                .Where(v => v.Id == line.VariantId && v.TrackInventory)
                .ExecuteUpdateAsync(s => s.SetProperty(v => v.InventoryQuantity, v => v.InventoryQuantity + line.Quantity), ct);
    }

    /// <summary>In-memory test databases only (no ExecuteUpdate, no transactions): same rules, not concurrency-safe.</summary>
    private async Task<(bool, Guid?)> ApplyTrackedAsync(IReadOnlyList<StockLine> lines, int sign, CancellationToken ct)
    {
        var ids = lines.Select(l => l.VariantId).ToList();
        var variants = await db.Variants.Where(v => ids.Contains(v.Id)).ToDictionaryAsync(v => v.Id, ct);
        foreach (var line in lines.Where(l => l.Quantity > 0))
        {
            if (!variants.TryGetValue(line.VariantId, out var v))
            {
                if (sign < 0) return (false, line.VariantId);
                continue;
            }
            if (sign < 0 && v.TrackInventory && v.InventoryQuantity < line.Quantity) return (false, line.VariantId);
        }
        foreach (var line in lines.Where(l => l.Quantity > 0 && variants.ContainsKey(l.VariantId)))
            if (variants[line.VariantId].TrackInventory) variants[line.VariantId].AdjustStock(sign * line.Quantity);
        await db.SaveChangesAsync(ct);
        return (true, null);
    }
}
