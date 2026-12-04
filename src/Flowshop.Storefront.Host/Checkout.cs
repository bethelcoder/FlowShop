using System.Globalization;
using System.Net;
using System.Text;
using Flowshop.BuildingBlocks.Storefront;
using Flowshop.Modules.Catalog.Application;
using Flowshop.Modules.Catalog.Contracts;
using Flowshop.Modules.Orders.Application;
using Flowshop.Modules.Orders.Contracts;
using Flowshop.Modules.Orders.Domain;
using Flowshop.Modules.Payments.Application;
using Flowshop.Modules.Payments.Domain;
using Flowshop.Modules.Payments.Gateways;
using Flowshop.Modules.Shipping.Application;
using Flowshop.Modules.Shipping.Contracts;
using Flowshop.Modules.Shipping.Domain;
using Flowshop.Modules.Themes;
using Flowshop.Modules.Shipping.Couriers;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using static Flowshop.Storefront.Host.StorefrontKit;

namespace Flowshop.Storefront.Host;

/// <summary>A cart priced from the catalogue right now (never from anything the browser sent).</summary>
public sealed record PricedCart(CartDrop Drop, IReadOnlyList<(SellableVariant Variant, int Quantity)> Lines)
{
    public long SubtotalCents => Lines.Sum(l => l.Variant.PriceCents * l.Quantity);
}

/// <summary>What the shopper typed on the checkout form (kept to re-show the form after an error).</summary>
public sealed record CheckoutForm(
    string Email = "", string Phone = "", string FirstName = "", string LastName = "",
    string? DeliveryMethod = null, string Line1 = "", string Line2 = "", string Suburb = "", string City = "",
    string Province = "", string PostalCode = "", string PickupDetails = "", string? PaymentMethod = null, string Note = "",
    string Rate = "", string PickupCode = "")
{
    public static CheckoutForm From(IFormCollection f)
    {
        string V(string key, int max) => (f[key].ToString() is var s && s.Length > max ? s[..max] : f[key].ToString()).Trim();
        return new CheckoutForm(V("email", 254), V("phone", 30), V("first_name", 100), V("last_name", 100),
            V("delivery", 40), V("line1", 120), V("line2", 120), V("suburb", 80), V("city", 80), V("province", 40),
            V("postal_code", 10), V("pickup", 300), V("payment", 40), V("note", 1000), V("rate", 60), V("pickup_code", 30));
    }
}

public static partial class Checkout
{
    public static readonly string[] Provinces =
        ["Eastern Cape", "Free State", "Gauteng", "KwaZulu-Natal", "Limpopo", "Mpumalanga", "Northern Cape", "North West", "Western Cape"];

    public static readonly TimeSpan GatewayWindow = TimeSpan.FromHours(1);
    public static readonly TimeSpan BankTransferWindow = TimeSpan.FromHours(72);

    public static string? CartToken(HttpContext http) => http.Request.Cookies[CartCookie];

    public static void SetCartCookie(HttpContext http, string token) =>
        http.Response.Cookies.Append(CartCookie, token, new CookieOptions
        {
            HttpOnly = true,
            SameSite = SameSiteMode.Lax,
            Secure = http.Request.IsHttps,
            MaxAge = TimeSpan.FromDays(30),
            IsEssential = true,
        });

    /// <summary>
    /// Prices the cart from the catalogue. Lines that can't be bought any more are removed, and quantities above
    /// the stock left are reduced, each with a message for the shopper.
    /// </summary>
    public static async Task<PricedCart> PriceAsync(HttpContext http)
    {
        var token = CartToken(http);
        var carts = http.RequestServices.GetRequiredService<CartService>();
        var products = http.RequestServices.GetRequiredService<ProductService>();
        var ct = http.RequestAborted;

        var lines = await carts.GetLinesAsync(token, ct);
        var sellable = (await products.GetSellableAsync(lines.Select(l => l.VariantId), ct)).ToDictionary(v => v.VariantId);
        var messages = new List<string>();
        var priced = new List<(SellableVariant, int)>();
        var gone = new List<Guid>();

        foreach (var line in lines)
        {
            if (!sellable.TryGetValue(line.VariantId, out var v) || !v.Available)
            {
                gone.Add(line.VariantId);
                messages.Add(v is null ? "An item in your cart is no longer available and was removed." : $"{Name(v)} sold out and was removed.");
                continue;
            }
            var quantity = line.Quantity;
            if (v.TrackInventory && quantity > v.InventoryQuantity)
            {
                quantity = v.InventoryQuantity;
                await carts.SetQuantityAsync(token, v.VariantId, quantity, ct);
                messages.Add($"Only {quantity} of {Name(v)} left, so we updated your cart.");
            }
            priced.Add((v, quantity));
        }
        if (gone.Count > 0) await carts.RemoveAsync(token, gone, ct);

        var items = priced.Select(p => new CartItemDrop(p.Item1.VariantId.ToString("N"), p.Item1.ProductTitle,
            p.Item1.VariantTitle, $"/products/{p.Item1.ProductHandle}?variant={p.Item1.VariantId:N}", p.Item1.ImageUrl,
            p.Item2, p.Item1.PriceCents, p.Item1.PriceCents * p.Item2, true)).ToList();
        var drop = new CartDrop(items.Sum(i => i.Quantity), items.Sum(i => i.LinePrice), items, messages);
        return new PricedCart(drop, priced);
    }

    private static string Name(SellableVariant v) => v.VariantTitle.Length > 0 ? $"{v.ProductTitle} ({v.VariantTitle})" : v.ProductTitle;

    // ------------------------------------------------------------------ checkout page

    public sealed record Options(IReadOnlyList<DeliveryMethodDto> Delivery, IReadOnlyList<(PaymentProvider Provider, string Name, bool TestMode)> Payment,
        string? PargoMapUrl = null);

    public static async Task<Options> LoadOptionsAsync(HttpContext http)
    {
        var ct = http.RequestAborted;
        var delivery = (await http.RequestServices.GetRequiredService<DeliveryMethodService>().ListAsync(ct)).Where(m => m.Enabled).ToList();
        var payment = (await http.RequestServices.GetRequiredService<PaymentMethodService>().ListAsync(ct))
            .Where(m => m.Enabled).Select(m => (m.Provider, ShopperName(m.Provider), m.TestMode)).ToList();
        // Pargo's map needs the store's token; without one, shoppers type the point instead.
        string? pargoMap = null;
        if (delivery.Any(m => m.Provider == DeliveryProvider.Pargo)
            && (await http.RequestServices.GetRequiredService<ShippingSettingsService>().GetAsync(ct)).PargoMapToken is { } token)
        {
            var mapUrl = http.RequestServices.GetRequiredService<IOptions<ShippingOptions>>().Value.PargoMapUrl;
            pargoMap = QueryHelpers.AddQueryString(mapUrl, "token", token);
        }
        return new Options(delivery, payment, pargoMap);
    }

    public static string ShopperName(PaymentProvider p) => p switch
    {
        PaymentProvider.PayFast => "Card, Instant EFT and more (PayFast)",
        PaymentProvider.Yoco => "Card (Yoco)",
        PaymentProvider.Ozow => "Instant EFT (Ozow)",
        PaymentProvider.BankTransfer => "Bank transfer (EFT): pay within 72 hours",
        _ => p.ToString(),
    };

    public static long ShippingFor(DeliveryMethodDto method, long subtotal) =>
        method.FreeOverCents is { } free && subtotal >= free ? 0 : method.PriceCents;

    /// <summary>A rate radio's value: the courier service and the price the shopper saw ("1731|8900").</summary>
    private static string RateValue(CourierRateDto r) => $"{r.Id}|{r.PriceCents}";

    private static (string Id, long? Price) ParseRate(string value)
    {
        var bar = value.LastIndexOf('|');
        return bar < 0 ? (value, null) : (value[..bar], long.TryParse(value[(bar + 1)..], out var p) ? p : null);
    }

    /// <summary>The live price the shopper picked, else the first one offered.</summary>
    private static CourierRateDto? Chosen(QuoteResult quote, string rate) =>
        quote.Rates.FirstOrDefault(r => r.Id == ParseRate(rate).Id) ?? quote.Rates.FirstOrDefault();

    public static IResult Page(HttpContext http, PricedCart cart, Options options, CheckoutForm form, IReadOnlyList<string> errors,
        int status = 200, QuoteResult? quote = null)
    {
        var store = Store(http);
        var sb = new StringBuilder();
        sb.Append(Head($"Checkout – {store.Name}"));
        sb.Append($"<header><a href=\"/\">{E(store.Name)}</a><a href=\"/cart\" class=\"muted\">← Back to cart</a></header>");
        sb.Append("<div class=\"layout\"><form method=\"post\" action=\"/checkout\" novalidate>");

        if (errors.Count > 0)
            sb.Append("<div class=\"errors\" role=\"alert\"><strong>Please check the following:</strong><ul>")
              .Append(string.Concat(errors.Select(e => $"<li>{E(e)}</li>"))).Append("</ul></div>");
        foreach (var m in cart.Drop.Messages) sb.Append($"<p class=\"notice\">{E(m)}</p>");

        sb.Append("<h2>Contact</h2>");
        sb.Append(Input("email", "Email", form.Email, "email", "email", required: true));
        sb.Append(Input("phone", "Cellphone number", form.Phone, "tel", "tel", required: true, hint: "For delivery updates, e.g. 082 123 4567"));
        sb.Append("<div class=\"row\">").Append(Input("first_name", "First name", form.FirstName, "text", "given-name", required: true))
          .Append(Input("last_name", "Last name", form.LastName, "text", "family-name", required: true)).Append("</div>");

        sb.Append("<h2>Delivery</h2>");
        if (options.Delivery.Count == 0) sb.Append("<p class=\"notice\">This store hasn't set up delivery yet.</p>");
        var selectedDelivery = Guid.TryParse(form.DeliveryMethod, out var chosen) ? chosen.ToString("N") : options.Delivery.FirstOrDefault()?.Id.ToString("N");
        CourierRateDto? chosenRate = null;
        foreach (var m in options.Delivery)
        {
            var id = m.Id.ToString("N");
            var price = ShippingFor(m, cart.SubtotalCents);
            var live = m.Provider == DeliveryProvider.BobGo;
            var quoted = live && quote is not null && id == selectedDelivery;
            var priceLabel = live
                ? (quoted ? "" : "<span class=\"muted small\">Priced for your address</span>")
                : price == 0 ? "Free" : Money(price);
            sb.Append($"<label class=\"choice\"><input type=\"radio\" name=\"delivery\" value=\"{id}\" data-kind=\"{m.Kind}\" data-provider=\"{m.Provider}\"{(live ? "" : $" data-label=\"{E(price == 0 ? "Free" : Money(price))}\" data-total=\"{E(Money(cart.SubtotalCents + price))}\"")}{(id == selectedDelivery ? " checked" : "")}>")
              .Append($"<span><strong>{E(m.Name)}</strong>{(m.Estimate is null || live ? "" : $" <span class=\"muted\">· {E(m.Estimate)}</span>")}")
              .Append(m.Kind == DeliveryKind.Collection && m.CollectionAddress is not null ? $"<br><span class=\"muted\">Collect from: {E(m.CollectionAddress)}</span>" : "")
              .Append(live && !quoted ? "<br><span class=\"muted small\">Enter your address below, then choose <em>Get delivery prices</em>.</span>" : "")
              .Append($"</span><span class=\"price\">{priceLabel}</span></label>");

            if (!quoted) continue;
            sb.Append($"<div class=\"rates\" data-for=\"{id}\">");
            if (quote!.Rates.Count == 0)
                sb.Append($"<p class=\"notice\">{E(quote.Problem ?? "No courier delivers to this address.")} Check the address, or choose another delivery option.</p>");
            chosenRate = Chosen(quote, form.Rate);
            foreach (var r in quote.Rates)
            {
                sb.Append($"<label class=\"choice\"><input type=\"radio\" name=\"rate\" value=\"{E(RateValue(r))}\" data-label=\"{E(r.PriceCents == 0 ? "Free" : Money(r.PriceCents))}\" data-total=\"{E(Money(cart.SubtotalCents + r.PriceCents))}\"{(r == chosenRate ? " checked" : "")}>")
                  .Append($"<span>{E(r.Name)}{(r.Estimate is null ? "" : $" <span class=\"muted\">· {E(r.Estimate)}</span>")}</span>")
                  .Append($"<span class=\"price\">{(r.PriceCents == 0 ? "Free" : Money(r.PriceCents))}</span></label>");
            }
            sb.Append("</div>");
        }

        sb.Append("<fieldset id=\"address\"><legend>Delivery address</legend>");
        sb.Append(Input("line1", "Street address", form.Line1, "text", "address-line1"));
        sb.Append(Input("line2", "Apartment, complex, unit (optional)", form.Line2, "text", "address-line2"));
        sb.Append("<div class=\"row\">").Append(Input("suburb", "Suburb", form.Suburb, "text", "address-level3"))
          .Append(Input("city", "City / town", form.City, "text", "address-level2")).Append("</div>");
        sb.Append("<div class=\"row\"><label>Province<select name=\"province\" autocomplete=\"address-level1\"><option value=\"\">Choose…</option>");
        foreach (var p in Provinces) sb.Append($"<option{(p == form.Province ? " selected" : "")}>{E(p)}</option>");
        sb.Append("</select></label>").Append(Input("postal_code", "Postal code", form.PostalCode, "text", "postal-code", inputMode: "numeric")).Append("</div>");
        if (options.Delivery.Any(m => m.Provider == DeliveryProvider.BobGo))
            sb.Append("<button type=\"submit\" name=\"action\" value=\"quote\" class=\"secondary\" id=\"quote\">Get delivery prices</button>");
        sb.Append("</fieldset>");

        sb.Append("<fieldset id=\"pickup\"><legend>Pickup point</legend>");
        sb.Append("<label>Which pickup point should we send it to?<textarea name=\"pickup\" rows=\"2\" placeholder=\"e.g. PAXI – PEP Sandton City, or Pargo point name and code\">")
          .Append(E(form.PickupDetails)).Append("</textarea></label>");
        sb.Append($"<input type=\"hidden\" name=\"pickup_code\" id=\"pickup-code\" value=\"{E(form.PickupCode)}\">");
        if (options.PargoMapUrl is { } map)
            sb.Append($"<div id=\"pargo\" data-map=\"{E(map)}\"><button type=\"button\" class=\"secondary\" id=\"pargo-open\">Choose a Pargo point on the map</button></div>")
              .Append("<dialog id=\"pargo-dialog\" aria-label=\"Choose a Pargo point\"><iframe title=\"Pargo points map\" allow=\"geolocation\"></iframe>")
              .Append("<button type=\"button\" class=\"secondary\" id=\"pargo-close\">Close</button></dialog>");
        sb.Append("</fieldset>");

        sb.Append("<h2>Payment</h2>");
        if (options.Payment.Count == 0) sb.Append("<p class=\"notice\">This store can't take payments yet.</p>");
        var selectedPayment = form.PaymentMethod ?? options.Payment.FirstOrDefault().Provider.ToString();
        foreach (var (provider, name, testMode) in options.Payment)
        {
            sb.Append($"<label class=\"choice\"><input type=\"radio\" name=\"payment\" value=\"{provider}\"{(provider.ToString() == selectedPayment ? " checked" : "")}>")
              .Append($"<span><strong>{E(name)}</strong>{(testMode ? " <span class=\"test\">Test mode</span>" : "")}</span></label>");
        }

        sb.Append("<label>Order note (optional)<textarea name=\"note\" rows=\"2\">").Append(E(form.Note)).Append("</textarea></label>");
        var canPay = cart.Lines.Count > 0 && options.Delivery.Count > 0 && options.Payment.Count > 0;
        sb.Append($"<button type=\"submit\"{(canPay ? "" : " disabled")}>Place order</button>");
        sb.Append("<p class=\"muted small\">Prices include VAT where the store is VAT-registered. Your details are used only to deliver this order.</p>");
        sb.Append("</form>");

        sb.Append(Summary(cart.Lines.Select(l => (Name(l.Variant), l.Variant.ImageUrl, l.Quantity, l.Variant.PriceCents * l.Quantity)).ToList(),
            cart.SubtotalCents, chosenRate?.PriceCents, cart.SubtotalCents + (chosenRate?.PriceCents ?? 0),
            chosenRate is null ? "Delivery is added once you choose a method." : null));
        sb.Append("</div>");
        sb.Append(DeliveryToggleScript);
        if (options.PargoMapUrl is not null) sb.Append(PargoScript);
        sb.Append("</body></html>");
        return Html(http, sb.ToString(), status);
    }

    /// <summary>Checks the form, reserves stock, creates the order and starts payment.</summary>
    public static async Task<IResult> PlaceOrderAsync(HttpContext http)
    {
        var ct = http.RequestAborted;
        var store = Store(http);
        var raw = await http.Request.ReadFormAsync(ct);
        var form = CheckoutForm.From(raw);
        var wantsQuote = raw["action"] == "quote"; // "Get delivery prices", not "Place order"
        var cart = await PriceAsync(http);
        var options = await LoadOptionsAsync(http);
        var errors = new List<string>();

        if (cart.Lines.Count == 0) return Results.Redirect("/cart");
        if (cart.Drop.Messages.Count > 0) return Page(http, cart, options, form, ["Your cart changed. Please check it before paying."], 409);

        if (!IsEmail(form.Email)) errors.Add("Enter a valid email address.");
        var phone = NormalisePhone(form.Phone);
        if (phone is null) errors.Add("Enter a valid cellphone number, e.g. 082 123 4567.");
        if (form.FirstName.Length == 0) errors.Add("Enter your first name.");
        if (form.LastName.Length == 0) errors.Add("Enter your last name.");

        var method = Guid.TryParse(form.DeliveryMethod, out var deliveryId) ? options.Delivery.FirstOrDefault(m => m.Id == deliveryId) : null;
        if (method is null) errors.Add("Choose a delivery method.");
        AddressDto? address = null;
        string? pickup = null;
        var addressErrors = new List<string>();
        if (method?.Kind == DeliveryKind.Courier)
        {
            if (form.Line1.Length == 0) addressErrors.Add("Enter your street address.");
            if (form.City.Length == 0) addressErrors.Add("Enter your city or town.");
            if (!Provinces.Contains(form.Province)) addressErrors.Add("Choose your province.");
            if (form.PostalCode.Length != 4 || !form.PostalCode.All(char.IsAsciiDigit)) addressErrors.Add("Enter your 4-digit postal code.");
            address = new AddressDto(form.Line1, Blank(form.Line2), Blank(form.Suburb), form.City, form.Province, form.PostalCode);
        }
        else if (method?.Kind == DeliveryKind.PickupPoint)
        {
            if (form.PickupCode.Length > 0 && !PargoCode().IsMatch(form.PickupCode))
                errors.Add("Choose your Pargo point again.");
            else if (form.PickupDetails.Length < 3 && form.PickupCode.Length == 0)
                errors.Add(method.Provider == DeliveryProvider.Pargo ? "Choose a Pargo point." : "Tell us which pickup point to send your order to.");
            pickup = form.PickupCode.Length == 0 || form.PickupDetails.Contains(form.PickupCode, StringComparison.OrdinalIgnoreCase)
                ? form.PickupDetails
                : $"{(form.PickupDetails.Length > 0 ? form.PickupDetails + " " : "")}(Pargo point {form.PickupCode})";
        }

        // Live courier prices: shown when asked for, and checked again when the order is placed.
        if (wantsQuote)
        {
            if (method?.Provider != DeliveryProvider.BobGo) return Page(http, cart, options, form, method is null ? ["Choose a delivery method."] : []);
            if (addressErrors.Count > 0) return Page(http, cart, options, form, addressErrors, 422);
            return Page(http, cart, options, form, [], quote: await QuoteAsync(http, method, address!, cart));
        }
        errors.AddRange(addressErrors);
        QuoteResult? quote = null;
        CourierRateDto? rate = null;
        if (method?.Provider == DeliveryProvider.BobGo && addressErrors.Count == 0)
        {
            quote = await QuoteAsync(http, method, address!, cart);
            var (rateId, shownPrice) = ParseRate(form.Rate);
            rate = quote.Rates.FirstOrDefault(r => r.Id == rateId);
            if (quote.Rates.Count == 0) errors.Add("No courier delivers to this address. Check it, or choose another delivery option.");
            else if (rate is null) errors.Add(form.Rate.Length == 0 ? "Choose a delivery price." : "Delivery prices changed for your address. Please choose again.");
            else if (rate.PriceCents != shownPrice) errors.Add($"Delivery now costs {(rate.PriceCents == 0 ? "nothing" : Money(rate.PriceCents))}. Check the total and place your order again.");
        }
        else if (method?.Kind == DeliveryKind.Collection)
        {
            pickup = method.CollectionAddress;
        }

        var payment = options.Payment.FirstOrDefault(p => p.Provider.ToString() == form.PaymentMethod);
        if (payment.Provider == default) errors.Add("Choose how you'd like to pay.");
        if (errors.Count > 0) return Page(http, cart, options, form, errors, 422, quote);

        // Hold the stock first: two shoppers can't both buy the last one.
        var inventory = http.RequestServices.GetRequiredService<InventoryService>();
        var stock = cart.Lines.Where(l => l.Variant.TrackInventory).Select(l => new StockLine(l.Variant.VariantId, l.Quantity)).ToList();
        var (reserved, soldOut) = await inventory.ReserveAsync(stock, ct);
        if (!reserved)
        {
            var name = cart.Lines.FirstOrDefault(l => l.Variant.VariantId == soldOut).Variant is { } v ? Name(v) : "An item";
            return Page(http, await PriceAsync(http), options, form, [$"{name} just sold out. Please update your cart."], 409);
        }

        OrderDto order;
        try
        {
            var business = store.Business;
            order = await http.RequestServices.GetRequiredService<OrderService>().CreateAsync(new NewOrder(
                form.Email, phone!, form.FirstName, form.LastName, Blank(form.Note),
                Enum.Parse<DeliveryType>(method!.Kind.ToString()),
                rate is not null && quote is { Fallback: false } ? $"{method.Name}: {rate.Name}" : method.Name,
                rate?.Estimate ?? method.Estimate, address, pickup,
                cart.Lines.Select(l => new OrderLineDto(l.Variant.VariantId, l.Variant.ProductId, l.Variant.ProductTitle,
                    Blank(l.Variant.VariantTitle), l.Variant.Sku, l.Variant.ImageUrl, l.Variant.PriceCents, l.Quantity,
                    l.Variant.PriceCents * l.Quantity)).ToList(),
                rate?.PriceCents ?? ShippingFor(method, cart.SubtotalCents),
                new SellerDto(store.Name, business?.LegalName, business?.VatNumber, business?.Address, business?.Email, business?.Phone),
                payment.Provider.ToString(), payment.TestMode,
                payment.Provider == PaymentProvider.BankTransfer ? BankTransferWindow : GatewayWindow), ct);
        }
        catch
        {
            await inventory.ReleaseAsync(stock, CancellationToken.None);
            throw;
        }

        await http.RequestServices.GetRequiredService<CartService>().ClearAsync(CartToken(http), CancellationToken.None);
        http.Response.Cookies.Delete(CartCookie);

        // Something just sold out: cached product pages would still say "in stock".
        if (cart.Lines.Any(l => l.Variant.TrackInventory && l.Variant.InventoryQuantity - l.Quantity <= 0))
            await http.RequestServices.GetRequiredService<IOutputCacheStore>().EvictByTagAsync(StorefrontPages.Tag(store.Id), CancellationToken.None);

        return await StartPaymentAsync(http, order);
    }

    private static Task<QuoteResult> QuoteAsync(HttpContext http, DeliveryMethodDto method, AddressDto address, PricedCart cart) =>
        http.RequestServices.GetRequiredService<CourierQuoteService>().QuoteAsync(method,
            new QuoteAddress(address.Line2 is null ? address.Line1 : $"{address.Line1}, {address.Line2}", address.Suburb, address.City, address.Province, address.PostalCode),
            cart.Lines.Select(l => new QuoteItem(Name(l.Variant), l.Variant.PriceCents, l.Quantity, l.Variant.WeightGrams)).ToList(),
            http.RequestAborted);

    [System.Text.RegularExpressions.GeneratedRegex("^[A-Za-z0-9_-]{2,30}$")]
    private static partial System.Text.RegularExpressions.Regex PargoCode();

    /// <summary>Sends the shopper to the payment provider (or to the order page for bank transfers).</summary>
    public static async Task<IResult> StartPaymentAsync(HttpContext http, OrderDto order)
    {
        var orderUrl = $"{BaseUrl(http)}/orders/{order.AccessToken}";
        if (!Enum.TryParse<PaymentProvider>(order.PaymentProvider, out var provider) || provider == PaymentProvider.BankTransfer)
            return Results.Redirect($"/orders/{order.AccessToken}");

        var start = await http.RequestServices.GetRequiredService<PaymentGateways>().StartAsync(provider, new PaymentRequest(
            Store(http).Id, order.Id, order.Number, order.TotalCents, $"Order {order.Number} from {Store(http).Name}",
            order.Email, order.FirstName, order.LastName, order.Phone, orderUrl + "?return=1", orderUrl + "?cancelled=1"), http.RequestAborted);

        if (start.Reference is { Length: > 0 } reference)
            await http.RequestServices.GetRequiredService<OrderService>().SetPaymentReferenceAsync(order.Id, reference, http.RequestAborted);

        return start.Kind switch
        {
            PaymentStartKind.Redirect => Results.Redirect(start.Url!),
            PaymentStartKind.PostForm => Html(http, AutoPost(start.Url!, start.Fields ?? [])),
            _ => Results.Redirect($"/orders/{order.AccessToken}?error=1"),
        };
    }

    // ------------------------------------------------------------------ order status page

    public static async Task<IResult> OrderPageAsync(HttpContext http, OrderDto order)
    {
        var store = Store(http);
        var q = http.Request.Query;
        var now = http.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow();
        Enum.TryParse<PaymentProvider>(order.PaymentProvider, out var provider);
        var sb = new StringBuilder();
        sb.Append(Head($"Order #{order.Number} – {store.Name}"));
        sb.Append($"<header><a href=\"/\">{E(store.Name)}</a><a href=\"/\" class=\"muted\">Continue shopping →</a></header><main class=\"narrow\">");

        var (title, text) = order.Status switch
        {
            OrderStatus.Paid => ("Thank you, your order is confirmed", "We've received your payment and emailed you a receipt."),
            OrderStatus.Fulfilled => ("Your order is on its way", order.TrackingNumber is null ? "The store has sent your order." : $"Tracking number: {order.TrackingNumber}"),
            OrderStatus.Cancelled => ("This order was cancelled", order.CancelReason ?? "Contact the store if you think this is a mistake."),
            _ when provider == PaymentProvider.BankTransfer => ("Order received: please pay by EFT", "Your order is reserved. It ships once the payment shows in the store's account."),
            _ when q.ContainsKey("return") => ("Confirming your payment…", "This usually takes a few seconds. This page refreshes by itself."),
            _ => ("Your order is waiting for payment", "Nothing has been charged yet."),
        };
        sb.Append($"<p class=\"muted\">Order #{order.Number}</p><h1>{E(title)}</h1><p>{E(text)}</p>");
        if (q.ContainsKey("error")) sb.Append("<p class=\"errors\">We couldn't start the payment. Please try again, or choose another way to pay by contacting the store.</p>");
        if (q.ContainsKey("cancelled") && order.Status == OrderStatus.AwaitingPayment) sb.Append("<p class=\"notice\">Payment was cancelled. You can try again below.</p>");
        if (order.PaymentTestMode) sb.Append("<p class=\"notice\"><span class=\"test\">Test mode</span> This store is testing payments; no real money moves.</p>");

        var awaiting = order.Status == OrderStatus.AwaitingPayment && (order.PaymentDueAt is null || order.PaymentDueAt > now);
        if (awaiting && provider == PaymentProvider.BankTransfer)
        {
            var start = await http.RequestServices.GetRequiredService<PaymentGateways>().StartAsync(provider, new PaymentRequest(
                store.Id, order.Id, order.Number, order.TotalCents, "", order.Email, order.FirstName, order.LastName, order.Phone, "", ""), http.RequestAborted);
            sb.Append("<div class=\"box\"><h2>Bank details</h2><dl>");
            foreach (var f in start.Fields ?? []) sb.Append($"<dt>{E(f.Key)}</dt><dd>{E(f.Value)}</dd>");
            sb.Append($"<dt>Amount</dt><dd><strong>{Money(order.TotalCents)}</strong></dd></dl>");
            if (order.PaymentDueAt is { } due) sb.Append($"<p class=\"muted small\">Please pay by {E(InvoiceRenderer.ToLocal(due).ToString("dddd d MMMM, HH:mm", CultureInfo.InvariantCulture))}, or the order is cancelled.</p>");
            sb.Append("</div>");
        }
        else if (awaiting)
        {
            sb.Append($"<form method=\"post\" action=\"/orders/{E(order.AccessToken)}/pay\"><button type=\"submit\">Pay {Money(order.TotalCents)} now</button></form>");
            if (q.ContainsKey("return")) sb.Append("<script>setTimeout(()=>location.reload(),4000)</script>");
        }

        sb.Append(Summary(order.Lines.Select(l => (l.VariantTitle is { Length: > 0 } v ? $"{l.Title} ({v})" : l.Title, l.ImageUrl, l.Quantity, l.TotalCents)).ToList(),
            order.SubtotalCents, order.ShippingCents, order.TotalCents, null));

        sb.Append("<div class=\"box\"><h2>Delivery</h2><p>").Append(E(order.DeliveryName));
        if (order.DeliveryEstimate is not null) sb.Append($" <span class=\"muted\">· {E(order.DeliveryEstimate)}</span>");
        sb.Append("</p>");
        if (order.ShippingAddress is { } a)
            sb.Append("<p>").Append(string.Join("<br>", new[] { a.Line1, a.Line2, a.Suburb, a.City, a.Province, a.PostalCode }.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => E(x!)))).Append("</p>");
        if (order.PickupDetails is not null) sb.Append($"<p>{E(order.PickupDetails)}</p>");
        if (order.TrackingUrl is { } url && Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps)
            sb.Append($"<p><a href=\"{E(url)}\" rel=\"noopener noreferrer\" target=\"_blank\">Track your parcel</a></p>");
        sb.Append("</div>");

        sb.Append($"<p><a href=\"/orders/{E(order.AccessToken)}/invoice\" target=\"_blank\">View {(string.IsNullOrWhiteSpace(order.Seller.VatNumber) ? "invoice" : "tax invoice")}</a></p>");
        if (order.Seller.Email is { } email) sb.Append($"<p class=\"muted small\">Questions? Email <a href=\"mailto:{E(email)}\">{E(email)}</a> and mention order #{order.Number}.</p>");
        sb.Append("<p class=\"muted small\">Keep this page's link private: anyone with it can see this order.</p>");
        sb.Append("</main></body></html>");
        return Html(http, sb.ToString());
    }

    // ------------------------------------------------------------------ HTML helpers

    /// <summary>Private pages: never cached anywhere, never indexed, link never leaked in a Referer header.</summary>
    public static IResult Html(HttpContext http, string html, int status = 200)
    {
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers["X-Robots-Tag"] = "noindex";
        // same-origin, not no-referrer: order URLs (secret tokens) never leave the site, but our own form posts keep
        // their Origin header. With no-referrer, browsers send "Origin: null" and the forgery check refuses checkout.
        http.Response.Headers["Referrer-Policy"] = "same-origin";
        return Results.Content(html, "text/html; charset=utf-8", statusCode: status);
    }

    /// <summary>PayFast needs a browser form POST: render the signed fields and submit them at once.</summary>
    public static string AutoPost(string url, IReadOnlyList<KeyValuePair<string, string>> fields)
    {
        var sb = new StringBuilder(Head("Taking you to payment…"));
        sb.Append($"<main class=\"narrow\"><h1>Taking you to payment…</h1><form id=\"pay\" method=\"post\" action=\"{E(url)}\">");
        foreach (var f in fields) sb.Append($"<input type=\"hidden\" name=\"{E(f.Key)}\" value=\"{E(f.Value)}\">");
        sb.Append("<button type=\"submit\">Continue to payment</button></form></main>");
        sb.Append("<script>document.getElementById('pay').submit()</script></body></html>");
        return sb.ToString();
    }

    private static string Summary(IReadOnlyList<(string Name, string? Image, int Quantity, long Total)> lines, long subtotal, long? shipping, long total, string? note)
    {
        var sb = new StringBuilder("<aside class=\"summary\"><h2>Order summary</h2>");
        foreach (var l in lines)
        {
            var img = l.Image is { } src && src.StartsWith("http", StringComparison.Ordinal) ? $"<img src=\"{E(src)}\" alt=\"\" loading=\"lazy\">" : "<span class=\"ph\"></span>";
            sb.Append($"<div class=\"line\">{img}<span>{E(l.Name)} <span class=\"muted\">× {l.Quantity}</span></span><span>{Money(l.Total)}</span></div>");
        }
        sb.Append($"<div class=\"tot\"><span>Subtotal</span><span>{Money(subtotal)}</span></div>");
        if (shipping is { } s) sb.Append($"<div class=\"tot\"><span>Delivery</span><span id=\"sum-ship\">{(s == 0 ? "Free" : Money(s))}</span></div>");
        sb.Append($"<div class=\"tot grand\"><span>Total</span><span id=\"sum-total\">{Money(total)}</span></div>");
        if (note is not null) sb.Append($"<p class=\"muted small\">{E(note)}</p>");
        return sb.Append("</aside>").ToString();
    }

    private static string Input(string name, string label, string value, string type, string autocomplete,
        bool required = false, string? hint = null, string? inputMode = null) =>
        $"<label>{E(label)}<input name=\"{name}\" type=\"{type}\" value=\"{E(value)}\" autocomplete=\"{autocomplete}\"" +
        $"{(required ? " required" : "")}{(inputMode is null ? "" : $" inputmode=\"{inputMode}\"")}>" +
        $"{(hint is null ? "" : $"<span class=\"muted small\">{E(hint)}</span>")}</label>";

    private static string Head(string title) => $"""
        <!doctype html><html lang="en-ZA"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
        <meta name="robots" content="noindex"><meta name="referrer" content="same-origin"><title>{E(title)}</title><style>{Css}</style></head><body>
        """;

    private const string Css = """
        *{box-sizing:border-box}body{margin:0;font:16px/1.5 system-ui,-apple-system,Segoe UI,Roboto,sans-serif;color:#1b1b1f;background:#fafafa}
        header{display:flex;justify-content:space-between;align-items:center;padding:16px 24px;background:#fff;border-bottom:1px solid #e4e4e7}
        header a{color:inherit;text-decoration:none;font-weight:600}header a.muted{font-weight:400}
        .layout{display:grid;grid-template-columns:minmax(0,1fr) 380px;gap:32px;max-width:1040px;margin:24px auto;padding:0 16px}
        @media(max-width:860px){.layout{grid-template-columns:1fr}.summary{order:-1}}
        .narrow{max-width:640px;margin:32px auto;padding:0 16px}
        form{background:#fff;border:1px solid #e4e4e7;border-radius:12px;padding:24px}main form{background:none;border:0;padding:0}
        h1{font-size:26px;margin:4px 0 8px}h2{font-size:18px;margin:24px 0 12px}h2:first-of-type{margin-top:0}
        label{display:block;margin:0 0 14px;font-size:14px;font-weight:500}
        input,select,textarea{display:block;width:100%;margin-top:4px;padding:10px 12px;font:inherit;border:1px solid #c9c9d0;border-radius:8px;background:#fff}
        input:focus,select:focus,textarea:focus{outline:2px solid #1b1b1f;outline-offset:1px}
        .row{display:grid;grid-template-columns:1fr 1fr;gap:12px}@media(max-width:520px){.row{grid-template-columns:1fr}}
        fieldset{border:0;padding:0;margin:8px 0 0}legend{font-weight:600;margin-bottom:8px}
        .choice{display:flex;gap:12px;align-items:flex-start;padding:12px 14px;border:1px solid #e4e4e7;border-radius:8px;margin-bottom:8px;font-weight:400;cursor:pointer}
        .choice input{width:auto;margin:4px 0 0}.choice span:nth-child(2){flex:1}.choice .price{font-weight:600}
        .choice:has(input:checked){border-color:#1b1b1f;background:#f7f7f8}
        button{display:block;width:100%;padding:14px;font:600 16px system-ui,sans-serif;color:#fff;background:#1b1b1f;border:0;border-radius:8px;cursor:pointer;margin-top:16px}
        button:disabled{opacity:.4;cursor:not-allowed}
        button.secondary{color:#1b1b1f;background:#fff;border:1px solid #1b1b1f;padding:10px;margin:4px 0 12px}
        .rates{margin:-4px 0 12px 28px}
        dialog{width:min(900px,96vw);height:min(640px,90vh);padding:12px;border:0;border-radius:12px}dialog iframe{width:100%;height:calc(100% - 64px);border:0}
        .muted{color:#5d5d66}.small{font-size:13px}
        .errors{background:#fef2f2;border:1px solid #fecaca;color:#991b1b;padding:12px 16px;border-radius:8px}.errors ul{margin:4px 0 0;padding-left:20px}
        .notice{background:#fffbeb;border:1px solid #fde68a;padding:10px 14px;border-radius:8px}
        .test{display:inline-block;font-size:11px;font-weight:600;text-transform:uppercase;letter-spacing:.04em;background:#fde68a;color:#78350f;padding:1px 6px;border-radius:4px}
        .summary,.box{background:#fff;border:1px solid #e4e4e7;border-radius:12px;padding:20px;align-self:start;margin-bottom:16px}
        .line{display:grid;grid-template-columns:48px 1fr auto;gap:12px;align-items:center;margin-bottom:12px;font-size:14px}
        .line img,.line .ph{width:48px;height:48px;object-fit:cover;border-radius:6px;background:#f4f4f5;display:block}
        .tot{display:flex;justify-content:space-between;padding:6px 0;font-size:14px}.grand{border-top:1px solid #e4e4e7;margin-top:8px;padding-top:12px;font-size:18px;font-weight:700}
        dl{display:grid;grid-template-columns:auto 1fr;gap:6px 16px;margin:0}dt{color:#5d5d66}dd{margin:0;font-weight:500}
        """;

    // Show only the address or pickup fields for the chosen delivery method. Works without JS too (all shown).
    private const string DeliveryToggleScript = """
        <script>
        (()=>{const a=document.getElementById('address'),p=document.getElementById('pickup');
        const u=()=>{const c=document.querySelector('input[name=delivery]:checked');const k=c?c.dataset.kind:'';
        const v=c?c.dataset.provider:'',q=document.getElementById('quote'),g=document.getElementById('pargo');
        a.hidden=k!=='Courier';p.hidden=k!=='PickupPoint';if(q)q.hidden=v!=='BobGo';if(g)g.hidden=v!=='Pargo';
        document.querySelectorAll('.rates').forEach(r=>r.hidden=!c||r.dataset.for!==c.value);
        const sh=document.getElementById('sum-ship'),t=document.getElementById('sum-total');if(!c||!sh||!t)return;
        const s=v==='BobGo'?document.querySelector('.rates[data-for="'+c.value+'"] input[name=rate]:checked'):c;
        if(s&&s.dataset.label){sh.textContent=s.dataset.label;t.textContent=s.dataset.total;}};
        document.querySelectorAll('input[name=delivery]').forEach(r=>r.addEventListener('change',u));u();
        document.querySelectorAll('input[name=rate]').forEach(r=>r.addEventListener('change',u));})();
        </script>
        """;

    // Pargo's map (in a dialog) posts the chosen point to this page; only messages from the map are accepted.
    private const string PargoScript = """
        <script>
        (()=>{const box=document.getElementById('pargo'),d=document.getElementById('pargo-dialog'),f=d.querySelector('iframe');
        const origin=new URL(box.dataset.map).origin,code=document.getElementById('pickup-code'),text=document.querySelector('textarea[name=pickup]');
        document.getElementById('pargo-open').addEventListener('click',()=>{if(!f.src)f.src=box.dataset.map;d.showModal();});
        document.getElementById('pargo-close').addEventListener('click',()=>d.close());
        window.addEventListener('message',e=>{if(e.origin!==origin||!e.data||typeof e.data!=='object')return;
        const p=e.data.pargoPointCode;if(typeof p!=='string'||!/^[A-Za-z0-9_-]{2,30}$/.test(p))return;
        const name=typeof e.data.storeName==='string'?e.data.storeName:'',addr=typeof e.data.addressSms==='string'?e.data.addressSms:'';
        code.value=p;text.value=[name,addr].filter(Boolean).join(', ').slice(0,260)+' ('+p+')';d.close();});})();
        </script>
        """;

    public static string Money(long cents) => InvoiceRenderer.Money(cents);

    private static string E(string? value) => WebUtility.HtmlEncode(value ?? "");

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    public static bool IsEmail(string value)
    {
        if (value.Length is < 3 or > 254 || value.Any(char.IsWhiteSpace)) return false;
        var at = value.IndexOf('@');
        return at > 0 && at == value.LastIndexOf('@') && value.IndexOf('.', at) > at + 1 && !value.EndsWith('.');
    }

    /// <summary>SA numbers become 0XXXXXXXXX; international numbers keep a leading +. Null if it doesn't look like a phone number.</summary>
    public static string? NormalisePhone(string value)
    {
        var digits = new string(value.Where(char.IsAsciiDigit).ToArray());
        if (value.TrimStart().StartsWith('+'))
        {
            if (digits.StartsWith("27") && digits.Length == 11) return "0" + digits[2..];
            return digits.Length is >= 8 and <= 15 ? "+" + digits : null;
        }
        if (digits.StartsWith("27") && digits.Length == 11) return "0" + digits[2..];
        return digits.Length == 10 && digits[0] == '0' ? digits : null;
    }
}
