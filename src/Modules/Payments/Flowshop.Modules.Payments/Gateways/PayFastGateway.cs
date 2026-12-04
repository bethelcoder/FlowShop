using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Web;

namespace Flowshop.Modules.Payments.Gateways;

/// <summary>
/// PayFast hosted checkout. The shopper's browser POSTs a signed form to PayFast; PayFast later calls our
/// notify_url (ITN). An ITN is trusted only if: the signature matches (with the merchant's passphrase), it is
/// for this merchant, PayFast's own server confirms it ("VALID"), and the amount equals the order total
/// (checked by the caller).
/// </summary>
public sealed class PayFastGateway(IHttpClientFactory http)
{
    public const string LiveHost = "https://www.payfast.co.za";
    public const string SandboxHost = "https://sandbox.payfast.co.za";

    public PaymentStart Start(PaymentRequest request, IReadOnlyDictionary<string, string> credentials, bool sandbox, string notifyUrl)
    {
        var fields = new List<KeyValuePair<string, string>>();
        void Add(string key, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value)) fields.Add(new(key, value.Trim()));
        }

        // Order matters: PayFast signs the fields in this documented order.
        Add("merchant_id", credentials["merchant_id"]);
        Add("merchant_key", credentials["merchant_key"]);
        Add("return_url", request.ReturnUrl);
        Add("cancel_url", request.CancelUrl);
        Add("notify_url", notifyUrl);
        Add("name_first", Truncate(request.FirstName, 100));
        Add("name_last", Truncate(request.LastName, 100));
        Add("email_address", Truncate(request.Email, 100));
        Add("cell_number", PayFastCellNumber(request.Phone));
        Add("m_payment_id", request.OrderId.ToString("N"));
        Add("amount", Amount(request.AmountCents));
        Add("item_name", Truncate(request.Description, 100));
        Add("custom_str1", request.StoreId.ToString("N"));

        fields.Add(new("signature", Signature(fields, credentials.GetValueOrDefault("passphrase"))));
        return new PaymentStart(PaymentStartKind.PostForm, (sandbox ? SandboxHost : LiveHost) + "/eng/process", fields);
    }

    public async Task<VerifiedNotification> VerifyAsync(IncomingNotification notification, IReadOnlyDictionary<string, string> credentials,
        bool sandbox, bool confirmWithServer, CancellationToken ct)
    {
        var pairs = ParseForm(notification.Body);
        var posted = pairs.LastOrDefault(p => p.Key == "signature").Value;
        if (string.IsNullOrEmpty(posted)) return VerifiedNotification.Reject("No signature.");

        // The signature covers every posted field except 'signature', in the order received.
        var signed = pairs.Where(p => p.Key != "signature").ToList();
        var expected = Signature(signed, credentials.GetValueOrDefault("passphrase"), includeEmpty: true);
        if (!FixedTimeEquals(expected, posted.ToLowerInvariant())) return VerifiedNotification.Reject("Signature mismatch.");

        string? Get(string key) => pairs.FirstOrDefault(p => p.Key == key).Value;
        if (Get("merchant_id") != credentials.GetValueOrDefault("merchant_id")) return VerifiedNotification.Reject("Wrong merchant.");

        if (confirmWithServer)
        {
            var client = http.CreateClient("payments");
            using var content = new StringContent(ParamString(signed, includeEmpty: true), Encoding.UTF8, "application/x-www-form-urlencoded");
            using var response = await client.PostAsync((sandbox ? SandboxHost : LiveHost) + "/eng/query/validate", content, ct);
            var body = (await response.Content.ReadAsStringAsync(ct)).Trim();
            if (!response.IsSuccessStatusCode || !string.Equals(body, "VALID", StringComparison.Ordinal))
                return VerifiedNotification.Reject("PayFast did not confirm the notification.");
        }

        if (!Guid.TryParseExact(Get("m_payment_id"), "N", out var orderId)) return VerifiedNotification.Reject("Unknown order.");
        if (!decimal.TryParse(Get("amount_gross"), NumberStyles.Number, CultureInfo.InvariantCulture, out var gross))
            return VerifiedNotification.Reject("No amount.");
        var pfPaymentId = Get("pf_payment_id");
        var status = Get("payment_status");
        if (status != "COMPLETE") return VerifiedNotification.Ignore($"Payment status {status}.") with { OrderId = orderId };

        return new VerifiedNotification(NotificationOutcome.Paid, OrderId: orderId, ExternalId: pfPaymentId ?? Get("signature"),
            AmountCents: (long)Math.Round(gross * 100m, MidpointRounding.AwayFromZero), PaymentReference: pfPaymentId);
    }

    // ---- signature helpers (public for tests)

    public static string Signature(IEnumerable<KeyValuePair<string, string>> fields, string? passphrase, bool includeEmpty = false)
    {
        var text = ParamString(fields, includeEmpty);
        if (!string.IsNullOrWhiteSpace(passphrase)) text += "&passphrase=" + Encode(passphrase.Trim());
        return Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(text)));
    }

    public static string ParamString(IEnumerable<KeyValuePair<string, string>> fields, bool includeEmpty = false) =>
        string.Join('&', fields.Where(f => includeEmpty || !string.IsNullOrEmpty(f.Value)).Select(f => f.Key + "=" + Encode(f.Value.Trim())));

    /// <summary>PHP urlencode(): letters, digits and -_. stay; space becomes '+'; everything else %XX (upper case).</summary>
    public static string Encode(string value)
    {
        var sb = new StringBuilder(value.Length * 2);
        foreach (var b in Encoding.UTF8.GetBytes(value))
        {
            var c = (char)b;
            if (char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.') sb.Append(c);
            else if (c == ' ') sb.Append('+');
            else sb.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }

    public static List<KeyValuePair<string, string>> ParseForm(string body) =>
        body.Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(part => part.Split('=', 2))
            .Select(kv => new KeyValuePair<string, string>(HttpUtility.UrlDecode(kv[0]), kv.Length > 1 ? HttpUtility.UrlDecode(kv[1]) : ""))
            .ToList();

    public static string Amount(long cents) => (cents / 100m).ToString("0.00", CultureInfo.InvariantCulture);

    /// <summary>PayFast wants a 10-digit SA number like 0821234567; anything else is left out (it's optional).</summary>
    public static string? PayFastCellNumber(string? phone)
    {
        if (phone is null) return null;
        var digits = new string(phone.Where(char.IsAsciiDigit).ToArray());
        if (digits.StartsWith("27") && digits.Length == 11) digits = "0" + digits[2..];
        return digits.Length == 10 && digits[0] == '0' ? digits : null;
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];

    private static bool FixedTimeEquals(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(a), Encoding.ASCII.GetBytes(b));
}
