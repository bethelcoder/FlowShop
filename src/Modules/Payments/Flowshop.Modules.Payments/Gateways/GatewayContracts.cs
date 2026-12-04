namespace Flowshop.Modules.Payments.Gateways;

public sealed class PaymentsOptions
{
    /// <summary>
    /// Public address of the Platform API that gateways call back (webhooks / ITN / notify), e.g. https://api.flowshop.co.za.
    /// Gateways can't reach localhost: in development use a tunnel (e.g. ngrok) if you need real callbacks.
    /// </summary>
    public string WebhookBaseUrl { get; set; } = "http://localhost:5100";

    /// <summary>PayFast ITN: also ask PayFast's server to confirm the notification (recommended; on in production).</summary>
    public bool PayFastServerConfirmation { get; set; } = true;

    public string NotifyUrl(string provider, Guid storeId) =>
        $"{WebhookBaseUrl.TrimEnd('/')}/api/webhooks/{provider.ToLowerInvariant()}/{storeId:N}";
}

/// <summary>What the gateway needs to take one payment for one order.</summary>
public sealed record PaymentRequest(
    Guid StoreId,
    Guid OrderId,
    int OrderNumber,
    long AmountCents,
    string Description,
    string Email,
    string FirstName,
    string LastName,
    string? Phone,
    string ReturnUrl,
    string CancelUrl);

public enum PaymentStartKind
{
    /// <summary>Send the shopper to <see cref="PaymentStart.Url"/>.</summary>
    Redirect,
    /// <summary>The shopper's browser must POST <see cref="PaymentStart.Fields"/> to <see cref="PaymentStart.Url"/> (PayFast).</summary>
    PostForm,
    /// <summary>No gateway: show <see cref="PaymentStart.Fields"/> as payment instructions (bank transfer).</summary>
    Instructions,
    Failed,
}

public sealed record PaymentStart(
    PaymentStartKind Kind,
    string? Url = null,
    IReadOnlyList<KeyValuePair<string, string>>? Fields = null,
    /// <summary>The gateway's id for this checkout, when it gives one up front (Yoco checkout id, Ozow request id).</summary>
    string? Reference = null,
    string? Error = null);

/// <summary>A webhook / ITN / notify call as received: exact body bytes (as text) and headers.</summary>
public sealed record IncomingNotification(string Body, IReadOnlyDictionary<string, string> Headers, string? RemoteIp);

public enum NotificationOutcome
{
    /// <summary>Genuine, and the payment went through.</summary>
    Paid,
    /// <summary>Genuine, but not a successful payment (cancelled, failed, refund...). Acknowledge and ignore.</summary>
    NotPaid,
    /// <summary>Failed verification. Never act on it.</summary>
    Rejected,
}

public sealed record VerifiedNotification(
    NotificationOutcome Outcome,
    string? Reason = null,
    /// <summary>Our order id, when the gateway echoes it back.</summary>
    Guid? OrderId = null,
    /// <summary>The checkout/request id we stored on the order, when the gateway only gives that.</summary>
    string? CheckoutReference = null,
    /// <summary>The gateway's unique id for this event or payment (idempotency key).</summary>
    string? ExternalId = null,
    long AmountCents = 0,
    /// <summary>The gateway's payment id to show on the order.</summary>
    string? PaymentReference = null)
{
    public static VerifiedNotification Reject(string reason) => new(NotificationOutcome.Rejected, reason);
    public static VerifiedNotification Ignore(string reason) => new(NotificationOutcome.NotPaid, reason);
}
