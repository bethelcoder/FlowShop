using System.Globalization;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;

namespace Flowshop.Modules.Payments.Gateways;

/// <summary>
/// Ozow instant EFT / PayShap via the Payments API (https://hub.ozow.com): we POST a payment request
/// (with a SHA-512 "HashCheck") and send the shopper to the returned URL. Ozow then posts a notification to our
/// NotifyUrl, whose "Hash" must match SHA-512 over the documented fields plus the merchant's private key.
/// Note: Ozow marks this API as the older integration (the newer "One API" uses OAuth + signed webhooks).
/// </summary>
public sealed class OzowGateway(IHttpClientFactory http)
{
    public const string ApiBase = "https://api.ozow.com";

    public async Task<PaymentStart> StartAsync(PaymentRequest request, IReadOnlyDictionary<string, string> credentials, bool testMode,
        string notifyUrl, CancellationToken ct)
    {
        // Ozow limits: bankReference max 20 characters (shows on the shopper's bank statement).
        var fields = new List<KeyValuePair<string, string>>
        {
            new("siteCode", credentials["site_code"]),
            new("countryCode", "ZA"),
            new("currencyCode", "ZAR"),
            new("amount", Amount(request.AmountCents)),
            new("transactionReference", request.OrderId.ToString("N")),
            new("bankReference", $"Order {request.OrderNumber}"[..Math.Min(20, $"Order {request.OrderNumber}".Length)]),
            new("optional1", request.StoreId.ToString("N")),
            new("customer", request.Email),
            new("cancelUrl", request.CancelUrl),
            new("errorUrl", request.CancelUrl),
            new("successUrl", request.ReturnUrl),
            new("notifyUrl", notifyUrl),
            new("isTest", testMode ? "true" : "false"),
        };
        var hashCheck = Hash(fields.Select(f => f.Value), credentials["private_key"]);

        var body = fields.ToDictionary(f => f.Key, f => (object)f.Value);
        body["isTest"] = testMode;
        body["hashCheck"] = hashCheck;

        try
        {
            var client = http.CreateClient("payments");
            using var message = new HttpRequestMessage(HttpMethod.Post, $"{ApiBase}/postpaymentrequest") { Content = JsonContent.Create(body) };
            message.Headers.Add("ApiKey", credentials["api_key"]);
            message.Headers.Add("Accept", "application/json");
            using var response = await client.SendAsync(message, ct);
            var result = await response.Content.ReadFromJsonAsync<PaymentRequestResponse>(ct);
            // Ozow answers 200 even when it rejects the request: only a URL with no error means success.
            return result is { Url.Length: > 0, ErrorMessage: null or "" } && result.Url.StartsWith("https://", StringComparison.Ordinal)
                ? new PaymentStart(PaymentStartKind.Redirect, result.Url, Reference: result.PaymentRequestId)
                : new PaymentStart(PaymentStartKind.Failed, Error: "Ozow refused the payment: " + (result?.ErrorMessage ?? $"HTTP {(int)response.StatusCode}"));
        }
        catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException or TaskCanceledException)
        {
            return new PaymentStart(PaymentStartKind.Failed, Error: "Couldn't reach Ozow. Please try again.");
        }
    }

    public VerifiedNotification Verify(IncomingNotification notification, IReadOnlyDictionary<string, string> credentials)
    {
        var form = PayFastGateway.ParseForm(notification.Body)
            .GroupBy(p => p.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Last().Value, StringComparer.OrdinalIgnoreCase);
        string Get(string key) => form.GetValueOrDefault(key) ?? "";

        if (!form.TryGetValue("Hash", out var posted) || posted.Length == 0) return VerifiedNotification.Reject("No hash.");

        // Notification hash order (differs from the request's).
        string[] order = ["SiteCode", "TransactionId", "TransactionReference", "Amount", "Status",
            "Optional1", "Optional2", "Optional3", "Optional4", "Optional5", "CurrencyCode", "IsTest", "StatusMessage"];
        var expected = Hash(order.Select(Get), credentials["private_key"]);
        if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(posted.ToLowerInvariant())))
            return VerifiedNotification.Reject("Hash mismatch.");
        if (!string.Equals(Get("SiteCode"), credentials["site_code"], StringComparison.OrdinalIgnoreCase)) return VerifiedNotification.Reject("Wrong site.");
        if (!Guid.TryParseExact(Get("TransactionReference"), "N", out var orderId)) return VerifiedNotification.Reject("Unknown order.");

        var status = Get("Status");
        if (!string.Equals(status, "Complete", StringComparison.OrdinalIgnoreCase))
            return VerifiedNotification.Ignore($"Ozow status {status}.") with { OrderId = orderId };
        if (!decimal.TryParse(Get("Amount"), NumberStyles.Number, CultureInfo.InvariantCulture, out var amount)) return VerifiedNotification.Reject("No amount.");

        var transactionId = Get("TransactionId");
        return new VerifiedNotification(NotificationOutcome.Paid, OrderId: orderId, ExternalId: transactionId.Length > 0 ? transactionId : posted,
            AmountCents: (long)Math.Round(amount * 100m, MidpointRounding.AwayFromZero), PaymentReference: transactionId);
    }

    /// <summary>Concatenate the non-empty values, append the private key, lower-case it all, SHA-512, lower-case hex.</summary>
    public static string Hash(IEnumerable<string> values, string privateKey)
    {
        var text = string.Concat(values.Where(v => !string.IsNullOrEmpty(v))) + privateKey;
        return Convert.ToHexStringLower(SHA512.HashData(Encoding.UTF8.GetBytes(text.ToLowerInvariant())));
    }

    public static string Amount(long cents) => (cents / 100m).ToString("0.00", CultureInfo.InvariantCulture);

    private sealed record PaymentRequestResponse(string? PaymentRequestId, string? Url, string? ErrorMessage);
}
