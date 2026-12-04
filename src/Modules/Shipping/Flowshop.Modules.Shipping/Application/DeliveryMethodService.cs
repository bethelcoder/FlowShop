using Flowshop.Modules.Shipping.Contracts;
using Flowshop.Modules.Shipping.Domain;
using Flowshop.Modules.Shipping.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Flowshop.Modules.Shipping.Application;

public sealed class DeliveryMethodService(ShippingDbContext db, TimeProvider clock)
{
    public const int MaxMethodsPerStore = 20;
    private const long MaxPriceCents = 100_000_00; // R100,000

    public async Task<IReadOnlyList<DeliveryMethodDto>> ListAsync(CancellationToken ct = default) =>
        (await db.DeliveryMethods.AsNoTracking().OrderBy(m => m.PriceCents).ThenBy(m => m.Name).ToListAsync(ct)).Select(ToDto).ToList();

    public Task<int> CountEnabledAsync(CancellationToken ct = default) => db.DeliveryMethods.CountAsync(m => m.Enabled, ct);

    public async Task<(DeliveryMethodDto? Method, IReadOnlyList<string> Errors)> SaveAsync(Guid? id, SaveDeliveryMethodRequest request, CancellationToken ct = default)
    {
        var errors = Validate(request);
        if (errors.Count > 0) return (null, errors);

        DeliveryMethod? method;
        if (id is null)
        {
            if (await db.DeliveryMethods.CountAsync(ct) >= MaxMethodsPerStore)
                return (null, [$"A store can have up to {MaxMethodsPerStore} delivery options."]);
            method = new DeliveryMethod(clock.GetUtcNow());
            db.DeliveryMethods.Add(method);
        }
        else
        {
            method = await db.DeliveryMethods.FirstOrDefaultAsync(m => m.Id == id, ct);
            if (method is null) return (null, ["Delivery option not found."]);
        }

        method.Update(request.Kind, request.Name.Trim(), request.PriceCents, request.FreeOverCents,
            Clean(request.Estimate), Clean(request.CollectionAddress), request.Enabled, request.Provider);
        await db.SaveChangesAsync(ct);
        return (ToDto(method), []);
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken ct = default) =>
        await db.DeliveryMethods.Where(m => m.Id == id).ExecuteDeleteAsync(ct) > 0;

    internal static List<string> Validate(SaveDeliveryMethodRequest r)
    {
        var errors = new List<string>();
        if (!Enum.IsDefined(r.Kind)) errors.Add("Pick courier, pickup point or collection.");
        if (string.IsNullOrWhiteSpace(r.Name) || r.Name.Trim().Length > 80) errors.Add("Give the option a name of up to 80 characters.");
        if (r.PriceCents is < 0 or > MaxPriceCents) errors.Add("Price must be between R0 and R100,000.");
        if (r.FreeOverCents is <= 0 or > MaxPriceCents) errors.Add("'Free over' must be more than R0.");
        if (r.Estimate?.Trim().Length > 60) errors.Add("Keep the delivery time under 60 characters.");
        if (r.Kind == DeliveryKind.Collection && string.IsNullOrWhiteSpace(r.CollectionAddress))
            errors.Add("Add the address shoppers collect from.");
        if (r.CollectionAddress?.Trim().Length > 300) errors.Add("Keep the address under 300 characters.");
        if (!Enum.IsDefined(r.Provider)) errors.Add("Unknown delivery provider.");
        else if (r.Provider == DeliveryProvider.BobGo && r.Kind != DeliveryKind.Courier) errors.Add("Live Bob Go prices are for courier delivery.");
        else if (r.Provider == DeliveryProvider.Pargo && r.Kind != DeliveryKind.PickupPoint) errors.Add("Pargo is a pickup point option.");
        return errors;
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static DeliveryMethodDto ToDto(DeliveryMethod m) =>
        new(m.Id, m.Kind, m.Name, m.PriceCents, m.FreeOverCents, m.Estimate, m.CollectionAddress, m.Enabled, m.Provider);
}
