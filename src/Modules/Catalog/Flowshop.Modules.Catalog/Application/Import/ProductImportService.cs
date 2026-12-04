using Flowshop.BuildingBlocks.Messaging;
using Flowshop.BuildingBlocks.Tenancy;
using Flowshop.Modules.Catalog.Contracts;
using Flowshop.Modules.Catalog.Domain;
using Flowshop.Modules.Catalog.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Flowshop.Modules.Catalog.Application.Import;

/// <summary>
/// Imports a Shopify or WooCommerce product export into the current store. The same file is sent twice:
/// first as a preview (nothing saved), then for real. Products whose URL handle the store already uses
/// are skipped, so running the same file again only adds what's missing.
/// </summary>
public sealed class ProductImportService(CatalogDbContext db, ProductService products, CollectionService collections, ITenantContext tenant)
{
    public const int MaxFileBytes = 10 * 1024 * 1024;
    public const int MaxProducts = 5_000;
    private const int MaxRowsInReport = 1_000;

    public async Task<ImportReport> RunAsync(byte[] file, bool save, CancellationToken ct = default)
    {
        var parsed = ProductCsv.Read(file);
        if (parsed.Products.Count > MaxProducts)
            throw new FormatException($"The file has {parsed.Products.Count:N0} products; import at most {MaxProducts:N0} at a time (split the file).");

        var existingHandles = (await db.Products.AsNoTracking().Select(p => p.Handle).ToListAsync(ct)).ToHashSet();
        var existingCollections = await db.Collections.AsNoTracking().ToDictionaryAsync(c => c.Title.ToLower(), c => c.Id, ct);
        var takenInFile = new HashSet<string>();

        // Decide every row first (handles, validation) so the preview and the real run agree.
        var plan = new List<(ImportedProduct Product, CreateProductRequest Request, ImportProductRow Row)>();
        foreach (var item in parsed.Products)
        {
            var handle = UniqueHandle(item.Handle ?? item.Title, takenInFile, existingHandles, fromFile: item.Handle is not null);
            var request = new CreateProductRequest(item.Title, item.Variants[0].PriceCents, item.Description, null, handle, item.Status,
                item.SeoTitle, item.SeoDescription, Images: [], Options: item.Options, Variants: item.Variants, WeightGrams: item.WeightGrams);

            var outcome = ImportOutcome.Create;
            string? problem = null;
            if (existingHandles.Contains(handle))
            {
                outcome = ImportOutcome.AlreadyExists;
                problem = $"Your store already has a product at /products/{handle}.";
            }
            else if (products.Validate(request) is { Count: > 0 } errors)
            {
                outcome = ImportOutcome.Invalid;
                problem = string.Join(" ", errors);
            }
            if (outcome == ImportOutcome.Create) takenInFile.Add(handle);

            plan.Add((item, request, new ImportProductRow(item.Row, item.Title, handle, item.Variants.Count, item.Images.Count,
                item.Status, outcome, problem)));
        }

        var toCreate = plan.Where(p => p.Row.Outcome == ImportOutcome.Create).ToList();
        var newCollections = toCreate.SelectMany(p => p.Product.Collections)
            .Where(c => c.Length <= 100 && !existingCollections.ContainsKey(c.ToLower()))
            .DistinctBy(c => c.ToLower())
            .ToList();
        var room = CollectionService.MaxCollections - existingCollections.Count;
        var warnings = parsed.Warnings.Select(w => new ImportIssueDto(w.Row, w.Product, w.Message)).ToList();
        if (newCollections.Count > room)
        {
            warnings.Add(new(0, "", $"Only {Math.Max(0, room)} of {newCollections.Count} new collections fit (a store can have {CollectionService.MaxCollections}); the rest were left out."));
            newCollections = newCollections.Take(Math.Max(0, room)).ToList();
        }

        var created = 0;
        if (save)
        {
            foreach (var title in newCollections)
            {
                var (collection, _) = await collections.SaveAsync(null, new SaveCollectionRequest(title), ct);
                if (collection is not null) existingCollections[title.ToLower()] = collection.Id;
            }

            var storeId = tenant.RequireTenantId();
            foreach (var (item, request, _) in toCreate)
            {
                var collectionIds = item.Collections
                    .Select(c => existingCollections.TryGetValue(c.ToLower(), out var id) ? id : (Guid?)null)
                    .OfType<Guid>().Distinct().ToList();

                var (product, _) = await products.CreateAsync(request with { CollectionIds = collectionIds },
                    beforeSave: p =>
                    {
                        if (item.Images.Count > 0) db.Enqueue(new CopyProductImages(storeId, p.Id, item.Images));
                    }, ct);
                if (product is not null) created++;
                db.ChangeTracker.Clear(); // keep memory flat on big files
            }
        }

        return new ImportReport(parsed.Format, save, save ? created : toCreate.Count,
            plan.Count(p => p.Row.Outcome == ImportOutcome.AlreadyExists),
            plan.Count(p => p.Row.Outcome == ImportOutcome.Invalid),
            toCreate.Sum(p => p.Product.Images.Count),
            newCollections,
            plan.Select(p => p.Row).OrderBy(r => r.Outcome == ImportOutcome.Create).ThenBy(r => r.Row).Take(MaxRowsInReport).ToList(),
            warnings);
    }

    /// <summary>
    /// Shopify handles are kept as they are (so old links still match); a clash with the store means
    /// "already imported". Names without a handle (WooCommerce) get -2, -3 ... when two share a name.
    /// </summary>
    private static string UniqueHandle(string source, HashSet<string> takenInFile, HashSet<string> existing, bool fromFile)
    {
        var handle = Product.ToHandle(source);
        if (fromFile || !takenInFile.Contains(handle)) return handle;
        for (var n = 2; ; n++)
        {
            var candidate = $"{handle[..Math.Min(handle.Length, 95)]}-{n}";
            if (!takenInFile.Contains(candidate) && !existing.Contains(candidate)) return candidate;
        }
    }
}
