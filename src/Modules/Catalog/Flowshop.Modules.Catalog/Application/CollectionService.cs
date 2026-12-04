using Flowshop.Modules.Catalog.Contracts;
using Flowshop.Modules.Catalog.Domain;
using Flowshop.Modules.Catalog.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Flowshop.Modules.Catalog.Application;

/// <summary>Hand-picked groups of products ("New in", "Dresses"). Scoped to the current store.</summary>
public sealed class CollectionService(CatalogDbContext db, IOptions<CatalogOptions> options)
{
    public const int MaxCollections = 200;

    public async Task<IReadOnlyList<CollectionDto>> ListAsync(CancellationToken ct = default)
    {
        var collections = await db.Collections.AsNoTracking().Include(c => c.Products).OrderBy(c => c.Title).ToListAsync(ct);
        return collections.Select(ToDto).ToList();
    }

    public async Task<CollectionDto?> GetAsync(Guid id, CancellationToken ct = default)
    {
        var collection = await db.Collections.AsNoTracking().Include(c => c.Products).FirstOrDefaultAsync(c => c.Id == id, ct);
        return collection is null ? null : ToDto(collection);
    }

    public async Task<(CollectionDto? Collection, IReadOnlyList<string> Errors)> SaveAsync(Guid? id, SaveCollectionRequest request, CancellationToken ct = default)
    {
        var errors = Validate(request);
        if (errors.Count > 0) return (null, errors);

        Collection? collection;
        if (id is { } existingId)
        {
            collection = await db.Collections.Include(c => c.Products).FirstOrDefaultAsync(c => c.Id == existingId, ct);
            if (collection is null) return (null, ["Collection not found."]);
        }
        else
        {
            if (await db.Collections.CountAsync(ct) >= MaxCollections) return (null, [$"A store can have at most {MaxCollections} collections."]);
            collection = new Collection(request.Title);
            db.Collections.Add(collection);
        }

        var handle = Product.ToHandle(string.IsNullOrWhiteSpace(request.Handle) ? (id is null ? request.Title : collection.Handle) : request.Handle);
        if (await db.Collections.AnyAsync(c => c.Handle == handle && c.Id != collection.Id, ct))
            return (null, [$"Another collection already uses the address '{handle}'."]);
        collection.UseHandle(handle);
        collection.Update(request.Title, ProductService.Clean(request.Description), ProductService.Clean(request.ImageUrl),
            request.Published, ProductService.Clean(request.SeoTitle), ProductService.Clean(request.SeoDescription), DateTimeOffset.UtcNow);

        if (request.ProductIds is not null)
        {
            var wanted = request.ProductIds.Distinct().ToList();
            var found = await db.Products.Where(p => wanted.Contains(p.Id)).Select(p => p.Id).ToListAsync(ct);
            if (found.Count != wanted.Count) return (null, ["One of the products doesn't exist."]);

            foreach (var link in collection.Products.ToList())
            {
                collection.Products.Remove(link);
                db.CollectionProducts.Remove(link);
            }
            await db.SaveChangesAsync(ct); // clear first: the (collection, product) key is reused below
            for (var i = 0; i < wanted.Count; i++)
            {
                var link = new CollectionProduct(collection.Id, wanted[i], i);
                collection.Products.Add(link);
                db.CollectionProducts.Add(link);
            }
        }

        await db.SaveChangesAsync(ct);
        return (await GetAsync(collection.Id, ct), []);
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var collection = await db.Collections.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (collection is null) return false;
        db.Collections.Remove(collection);
        await db.SaveChangesAsync(ct);
        return true;
    }

    // ---------------- storefront ----------------

    public async Task<IReadOnlyList<CollectionDto>> ListPublishedAsync(CancellationToken ct = default)
    {
        var collections = await db.Collections.AsNoTracking().Include(c => c.Products).Where(c => c.Published).OrderBy(c => c.Title).ToListAsync(ct);
        return collections.Select(ToDto).ToList();
    }

    /// <summary>A published collection and one page of its active products, in the merchant's order.</summary>
    public async Task<(CollectionDto Collection, IReadOnlyList<ProductSummaryDto> Products, int Total)?> FindPublishedAsync(
        string handle, int take = 48, int skip = 0, CancellationToken ct = default)
    {
        var collection = await db.Collections.AsNoTracking().Include(c => c.Products)
            .FirstOrDefaultAsync(c => c.Handle == handle && c.Published, ct);
        if (collection is null) return null;

        var active = from link in db.CollectionProducts.AsNoTracking()
                     join product in db.Products.AsNoTracking() on link.ProductId equals product.Id
                     where link.CollectionId == collection.Id && product.Status == ProductStatus.Active
                     orderby link.Position
                     select product;
        var total = await active.CountAsync(ct);
        var page = await ProductService.Summaries(active.Skip(Math.Max(0, skip)).Take(Math.Clamp(take, 1, 250))).ToListAsync(ct);
        return (ToDto(collection), page, total);
    }

    private List<string> Validate(SaveCollectionRequest r)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(r.Title) || r.Title.Trim().Length > 200) errors.Add("A collection needs a title under 200 characters.");
        if (r.Description?.Length > 5_000) errors.Add("Keep the description under 5,000 characters.");
        if (!string.IsNullOrWhiteSpace(r.ImageUrl) && !options.Value.IsAllowedImage(r.ImageUrl.Trim())) errors.Add("Upload the collection image instead of linking to it.");
        if (r.SeoTitle?.Trim().Length > 70) errors.Add("Keep the search engine title under 70 characters.");
        if (r.SeoDescription?.Trim().Length > 320) errors.Add("Keep the search engine description under 320 characters.");
        if (r.ProductIds?.Count > 5_000) errors.Add("A collection can hold at most 5,000 products.");
        return errors;
    }

    private static CollectionDto ToDto(Collection c) => new(
        c.Id, c.Title, c.Handle, c.Description, c.ImageUrl, c.Published, c.SeoTitle, c.SeoDescription,
        c.Products.OrderBy(p => p.Position).Select(p => p.ProductId).ToList(), c.UpdatedAt);
}
