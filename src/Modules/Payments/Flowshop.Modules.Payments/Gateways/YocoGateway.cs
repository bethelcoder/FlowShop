using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Flowshop.Modules.Payments.Gateways;

/// <summary>
/// Yoco Checkout API (https://developer.yoco.com). We create a checkout with the merchant's secret key and send
/// the shopper to its redirectUrl. Yoco confirms payment with a webhook signed the "Standard Webhooks" way:
/// HMAC-SHA256 over "{webhook-id}.{webhook-timestamp}.{body}" with the secret returned when we registered the webhook.
/// </summary>
public sealed class YocoGateway(IHttpClientFactory http, TimeProvider clock)
{
    public const string ApiBase = "https://payments.yoco.com/api";
    public static readonly TimeSpan Tolerance = TimeSpan.FromMinutes(5);

    public async Task<PaymentStart> StartAsync(PaymentRequest request, IReadOnlyDictionary<string, string> credentials, CancellationToken ct)
    {
        var client = Client(credentials["secret_key"]);
        using var message = new HttpRequestMessage(HttpMethod.Post, $"{ApiBase}/checkouts")
        {
            Content = JsonContent.Create(new
            {
                amount = request.AmountCents,
                currency = "ZAR",
                successUrl = request.ReturnUrl,
                cancelUrl = request.CancelUrl,
                failureUrl = request.CancelUrl,
                externalId = request.OrderId.ToString("N"),
                metadata = new Dictionary<string, string>
                {
                    ["orderId"] = request.OrderId.ToString("N"),
                    ["storeId"] = request.StoreId.ToString("N"),
                    ["orderNumber"] = request.OrderNumber.ToString(CultureInfo.InvariantCulture),
                },
            }),
        };
        // Same order → same key: a retried click can't create a second checkout for one order.
        message.Headers.Add("Idempotency-Key", request.OrderId.ToString());

        using var response = await client.SendAsync(message, ct);
        if (!response.IsSuccessStatusCode)
            return new PaymentStart(PaymentStartKind.Failed, Error: $"Yoco refused the payment ({(int)response.StatusCode}). Check the secret key.");
        var checkout = await response.Content.ReadFromJsonAsync<CheckoutResponse>(ct);
        return checkout?.RedirectUrl is { Length: > 0 } url && url.StartsWith("https://", StringComparison.Ordinal)
            ? new PaymentStart(PaymentStartKind.Redirect, url, Reference: checkout.Id)
            : new PaymentStart(PaymentStartKind.Failed, Error: "Yoco didn't return a payment page.");
    }

    /// <summary>Registers our webhook URL with the merchant's Yoco account. Returns the signing secret (shown only once).</summary>
    public async Task<(string? Secret, string? Error)> RegisterWebhookAsync(string secretKey, string url, CancellationToken ct)
    {
        try
        {
            using var response = await Client(secretKey).PostAsJsonAsync($"{ApiBase}/webhooks",
                new { name = "Flowshop", url, events = new[] { "payment.succeeded" } }, ct);
            if (!response.IsSuccessStatusCode) return (null, $"Yoco didn't accept the webhook ({(int)response.StatusCode}).");
            var body = await response.Content.ReadFromJsonAsync<WebhookResponse>(ct);
            return body?.Secret is { Length: > 0 } secret ? (secret, null) : (null, "Yoco didn't return a webhook secret.");
        }
        catch (HttpRequestException ex)
        {
            return (null, "Couldn't reach Yoco: " + ex.Message);
        }
    }

    public VerifiedNotification Verify(IncomingNotification notification, string? webhookSecret)
    {
        if (string.IsNullOrEmpty(webhookSecret)) return VerifiedNotification.Reject("No webhook secret saved for this store.");
        if (!VerifySignature(notification, webhookSecret, clock.GetUtcNow(), out var reason)) return VerifiedNotification.Reject(reason!);

        WebhookEvent? evt;
        try { evt = JsonSerializer.Deserialize<WebhookEvent>(notification.Body, Json); }
        catch (JsonException) { return VerifiedNotification.Reject("Unreadable body."); }
        if (evt?.Payload is null) return VerifiedNotification.Reject("Unreadable body.");

        if (evt.Type != "payment.succeeded" || evt.Payload.Status is not ("succeeded" or null))
            return VerifiedNotification.Ignore($"Event {evt.Type}.");

        var metadata = evt.Payload.Metadata ?? [];
        Guid? orderId = metadata.TryGetValue("orderId", out var o) && Guid.TryParseExact(o?.ToString(), "N", out var parsed) ? parsed : null;
        var checkoutId = metadata.TryGetValue("checkoutId", out var c) ? c?.ToString() : null;

        return new VerifiedNotification(NotificationOutcome.Paid, OrderId: orderId, CheckoutReference: checkoutId,
            ExternalId: evt.Payload.Id ?? notification.Headers.GetValueOrDefault("webhook-id"),
            AmountCents: evt.Payload.Amount, PaymentReference: evt.Payload.Id);
    }

    /// <summary>Standard Webhooks verification (public for tests).</summary>
    public static bool VerifySignature(IncomingNotification notification, string secret, DateTimeOffset now, out string? reason)
    {
        reason = null;
        var headers = notification.Headers;
        if (!headers.TryGetValue("webhook-id", out var id) || !headers.TryGetValue("webhook-timestamp", out var timestamp)
            || !headers.TryGetValue("webhook-signature", out var signatures))
        {
            reason = "Missing webhook headers.";
            return false;
        }
        if (!long.TryParse(timestamp, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            || (now - DateTimeOffset.FromUnixTimeSeconds(seconds)).Duration() > Tolerance)
        {
            reason = "Timestamp too old or invalid.";
            return false;
        }

        byte[] key;
        try { key = Convert.FromBase64String(secret.StartsWith("whsec_", StringComparison.Ordinal) ? secret[6..] : secret); }
        catch (FormatException) { reason = "Bad webhook secret."; return false; }

        var expected = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes($"{id}.{timestamp}.{notification.Body}"));
        foreach (var entry in signatures.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = entry.Split(',', 2);
            if (parts.Length != 2 || parts[0] != "v1") continue;
            try
            {
                if (CryptographicOperations.FixedTimeEquals(expected, Convert.FromBase64String(parts[1]))) return true;
            }
            catch (FormatException) { }
        }
        reason = "Signature mismatch.";
        return false;
    }

    private HttpClient Client(string secretKey)
    {
        var client = http.CreateClient("payments");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", secretKey);
        return client;
    }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private sealed record CheckoutResponse(string? Id, string? RedirectUrl, string? Status);
    private sealed record WebhookResponse(string? Id, string? Secret, string? Mode);
    private sealed record WebhookEvent(string? Id, string? Type, WebhookPayment? Payload);
    private sealed record WebhookPayment(
        string? Id, long Amount, string? Currency, string? Status, string? Mode,
        [property: JsonPropertyName("metadata")] Dictionary<string, object?>? Metadata);
}
