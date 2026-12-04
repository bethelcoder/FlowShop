using System.Globalization;
using System.Net;
using System.Text;
using Flowshop.Modules.Orders.Contracts;
using Flowshop.Modules.Orders.Domain;

namespace Flowshop.Modules.Orders.Application;

/// <summary>
/// A printable invoice (HTML; "Save as PDF" from the browser). When the seller is VAT registered it is a
/// SARS-style tax invoice: the words "Tax Invoice", seller name, address and VAT number, a unique number,
/// the date, what was sold with quantities and prices, the total and the VAT included, and the buyer's details.
/// Every value is HTML-encoded.
/// </summary>
public static class InvoiceRenderer
{
    private static readonly TimeZoneInfo SouthAfrica = FindSouthAfrica();

    public static string InvoiceNumber(OrderDto order) => $"INV-{order.Number}";

    public static string Render(OrderDto order)
    {
        var seller = order.Seller;
        var taxInvoice = !string.IsNullOrWhiteSpace(seller.VatNumber);
        var date = ToLocal(order.PaidAt ?? order.CreatedAt);
        var sb = new StringBuilder();

        sb.Append("""
            <!doctype html><html lang="en-ZA"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
            <meta name="robots" content="noindex">
            """);
        sb.Append($"<title>{E(taxInvoice ? "Tax Invoice" : "Invoice")} {E(InvoiceNumber(order))}</title>");
        sb.Append("""
            <style>
              body{font:14px/1.5 system-ui,-apple-system,Segoe UI,Roboto,sans-serif;color:#1b1b1f;max-width:800px;margin:24px auto;padding:0 16px}
              h1{font-size:24px;margin:0 0 4px} .muted{color:#5d5d66} .grid{display:flex;justify-content:space-between;gap:24px;flex-wrap:wrap;margin:24px 0}
              table{width:100%;border-collapse:collapse;margin-top:16px} th,td{text-align:left;padding:8px;border-bottom:1px solid #e4e4e7} td.n,th.n{text-align:right}
              .totals td{border:0;padding:4px 8px} .total td{font-weight:700;font-size:16px;border-top:2px solid #1b1b1f}
              .badge{display:inline-block;padding:2px 8px;border-radius:999px;background:#f4f4f5;font-size:12px}
              .print{margin-top:24px} @media print{.print{display:none} body{margin:0}}
            </style></head><body>
            """);

        sb.Append($"<h1>{E(taxInvoice ? "Tax Invoice" : "Invoice")}</h1>");
        sb.Append($"<div class=\"muted\">{E(InvoiceNumber(order))} · Order #{order.Number} · {E(date.ToString("d MMMM yyyy", CultureInfo.InvariantCulture))}</div>");
        sb.Append($"<div><span class=\"badge\">{E(StatusText(order.Status))}</span></div>");

        sb.Append("<div class=\"grid\"><div><strong>From</strong><br>");
        sb.Append(E(seller.LegalName ?? seller.Name));
        if (seller.LegalName is not null && seller.LegalName != seller.Name) sb.Append($"<br><span class=\"muted\">Trading as {E(seller.Name)}</span>");
        if (seller.Address is not null) sb.Append("<br>").Append(Lines(seller.Address));
        if (taxInvoice) sb.Append($"<br>VAT no. {E(seller.VatNumber!)}");
        if (seller.Email is not null) sb.Append($"<br>{E(seller.Email)}");
        if (seller.Phone is not null) sb.Append($"<br>{E(seller.Phone)}");
        sb.Append("</div><div><strong>To</strong><br>");
        sb.Append(E(order.CustomerName)).Append("<br>").Append(E(order.Email)).Append("<br>").Append(E(order.Phone));
        if (order.ShippingAddress is { } a)
            sb.Append("<br>").Append(Lines(string.Join('\n', new[] { a.Line1, a.Line2, a.Suburb, a.City, a.Province, a.PostalCode }.Where(x => !string.IsNullOrWhiteSpace(x)))!));
        sb.Append("</div></div>");

        sb.Append("<table><thead><tr><th>Item</th><th class=\"n\">Qty</th><th class=\"n\">Unit price</th><th class=\"n\">Amount</th></tr></thead><tbody>");
        foreach (var line in order.Lines)
        {
            var name = line.VariantTitle is { Length: > 0 } v ? $"{line.Title} ({v})" : line.Title;
            sb.Append($"<tr><td>{E(name)}{(line.Sku is null ? "" : $"<br><span class=\"muted\">SKU {E(line.Sku)}</span>")}</td>")
              .Append($"<td class=\"n\">{line.Quantity}</td><td class=\"n\">{Money(line.UnitPriceCents)}</td><td class=\"n\">{Money(line.TotalCents)}</td></tr>");
        }
        sb.Append($"<tr><td>Delivery: {E(order.DeliveryName)}</td><td class=\"n\">1</td><td class=\"n\">{Money(order.ShippingCents)}</td><td class=\"n\">{Money(order.ShippingCents)}</td></tr>");
        sb.Append("</tbody></table><table class=\"totals\">");
        sb.Append($"<tr><td class=\"n\">Subtotal</td><td class=\"n\" style=\"width:140px\">{Money(order.SubtotalCents)}</td></tr>");
        sb.Append($"<tr><td class=\"n\">Delivery</td><td class=\"n\">{Money(order.ShippingCents)}</td></tr>");
        sb.Append($"<tr class=\"total\"><td class=\"n\">Total (ZAR)</td><td class=\"n\">{Money(order.TotalCents)}</td></tr>");
        if (taxInvoice) sb.Append($"<tr><td class=\"n muted\">VAT included at 15%</td><td class=\"n muted\">{Money(order.VatCents)}</td></tr>");
        sb.Append("</table>");

        sb.Append($"<p class=\"muted\">Payment: {E(order.PaymentProvider == "BankTransfer" ? "Bank transfer (EFT)" : order.PaymentProvider)}");
        if (order.PaymentReference is not null) sb.Append($" · Ref {E(order.PaymentReference)}");
        sb.Append("</p>");
        if (!taxInvoice) sb.Append("<p class=\"muted\">The seller is not registered for VAT.</p>");
        sb.Append("<p class=\"print\"><button onclick=\"window.print()\">Print or save as PDF</button></p></body></html>");
        return sb.ToString();
    }

    public static string StatusText(OrderStatus status) => status switch
    {
        OrderStatus.AwaitingPayment => "Awaiting payment",
        OrderStatus.Paid => "Paid",
        OrderStatus.Fulfilled => "Paid · Sent",
        OrderStatus.Cancelled => "Cancelled",
        _ => status.ToString(),
    };

    public static string Money(long cents) => "R" + (cents / 100m).ToString("#,##0.00", CultureInfo.InvariantCulture);

    public static DateTimeOffset ToLocal(DateTimeOffset value) => TimeZoneInfo.ConvertTime(value, SouthAfrica);

    private static string E(string value) => WebUtility.HtmlEncode(value);

    private static string Lines(string value) => string.Join("<br>", value.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(E));

    private static TimeZoneInfo FindSouthAfrica()
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById("Africa/Johannesburg"); }
        catch (TimeZoneNotFoundException) { return TimeZoneInfo.CreateCustomTimeZone("SAST", TimeSpan.FromHours(2), "SAST", "SAST"); }
    }
}
