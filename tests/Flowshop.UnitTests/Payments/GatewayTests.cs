using System.Security.Cryptography;
using System.Text;
using Flowshop.Modules.Payments.Gateways;

namespace Flowshop.UnitTests.Payments;

public class PayFastTests
{
    private static readonly Dictionary<string, string> Credentials = new()
    {
        ["merchant_id"] = "10000100", ["merchant_key"] = "46f0cd694581a", ["passphrase"] = "jt7NOE43FZPn",
    };

    private static PaymentRequest Request(long cents = 129_900) => new(Guid.NewGuid(), Guid.NewGuid(), 1001, cents, "Order 1001 from Mpho's Shop",
        "thandi@example.co.za", "Thandi", "Nkosi", "+27 82 123 4567", "https://demo.test/orders/abc?return=1", "https://demo.test/orders/abc?cancelled=1");

    [Theory]
    [InlineData("Hello World!", "Hello+World%21")]
    [InlineData("a~b*c'd", "a%7Eb%2Ac%27d")]
    [InlineData("Mpho's Shop & Co", "Mpho%27s+Shop+%26+Co")]
    [InlineData("é", "%C3%A9")]
    [InlineData("safe-_.AZ09", "safe-_.AZ09")]
    public void Encodes_like_php_urlencode(string value, string expected) => Assert.Equal(expected, PayFastGateway.Encode(value));

    [Fact]
    public void Signs_fields_in_order_with_the_passphrase()
    {
        var start = new PayFastGateway(null!).Start(Request(), Credentials, sandbox: true, "https://api.test/api/webhooks/payfast/x");
        Assert.Equal(PaymentStartKind.PostForm, start.Kind);
        Assert.Equal("https://sandbox.payfast.co.za/eng/process", start.Url);

        var fields = start.Fields!;
        Assert.Equal("merchant_id", fields[0].Key);
        Assert.Equal("signature", fields[^1].Key);
        Assert.Equal("1299.00", fields.Single(f => f.Key == "amount").Value);
        Assert.Equal("0821234567", fields.Single(f => f.Key == "cell_number").Value);

        var text = string.Join('&', fields.SkipLast(1).Select(f => $"{f.Key}={PayFastGateway.Encode(f.Value)}")) + "&passphrase=jt7NOE43FZPn";
        Assert.Equal(Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(text))), fields[^1].Value);
    }

    private static string Itn(Guid orderId, string amount, string status = "COMPLETE", string merchant = "10000100", string? passphrase = "jt7NOE43FZPn")
    {
        var fields = new List<KeyValuePair<string, string>>
        {
            new("m_payment_id", orderId.ToString("N")), new("pf_payment_id", "1089250"), new("payment_status", status),
            new("item_name", "Order 1001"), new("item_description", ""), new("amount_gross", amount), new("amount_fee", "-2.30"),
            new("amount_net", "1296.70"), new("custom_str1", ""), new("name_first", "Thandi"), new("merchant_id", merchant),
        };
        fields.Add(new("signature", PayFastGateway.Signature(fields, passphrase, includeEmpty: true)));
        return PayFastGateway.ParamString(fields, includeEmpty: true);
    }

    private static Task<VerifiedNotification> Verify(string body) =>
        new PayFastGateway(null!).VerifyAsync(new IncomingNotification(body, new Dictionary<string, string>(), "197.97.145.144"),
            Credentials, sandbox: true, confirmWithServer: false, CancellationToken.None);

    [Fact]
    public async Task Accepts_a_correctly_signed_complete_itn()
    {
        var orderId = Guid.NewGuid();
        var result = await Verify(Itn(orderId, "1299.00"));
        Assert.Equal(NotificationOutcome.Paid, result.Outcome);
        Assert.Equal(orderId, result.OrderId);
        Assert.Equal(129_900, result.AmountCents);
        Assert.Equal("1089250", result.ExternalId);
    }

    [Fact]
    public async Task Rejects_tampering_wrong_merchant_and_wrong_passphrase()
    {
        var body = Itn(Guid.NewGuid(), "1299.00");
        Assert.Equal(NotificationOutcome.Rejected, (await Verify(body.Replace("amount_gross=1299.00", "amount_gross=1.00"))).Outcome);
        Assert.Equal(NotificationOutcome.Rejected, (await Verify(Itn(Guid.NewGuid(), "1299.00", merchant: "999"))).Outcome);
        Assert.Equal(NotificationOutcome.Rejected, (await Verify(Itn(Guid.NewGuid(), "1299.00", passphrase: "guess"))).Outcome);
        Assert.Equal(NotificationOutcome.Rejected, (await Verify("m_payment_id=x")).Outcome);
    }

    [Fact]
    public async Task Ignores_payments_that_are_not_complete()
    {
        var result = await Verify(Itn(Guid.NewGuid(), "1299.00", status: "CANCELLED"));
        Assert.Equal(NotificationOutcome.NotPaid, result.Outcome);
    }

    [Theory]
    [InlineData("082 123 4567", "0821234567")]
    [InlineData("+27821234567", "0821234567")]
    [InlineData("12345", null)]
    [InlineData(null, null)]
    public void Formats_cell_numbers(string? input, string? expected) => Assert.Equal(expected, PayFastGateway.PayFastCellNumber(input));
}

public class YocoTests
{
    // Test vector from the Standard Webhooks specification (which Yoco follows).
    private const string Secret = "whsec_MfKQ9r8GKYqrTwjUPD8ILPZIo2LaLaSw";
    private const string Body = """{"test": 2432232314}""";
    private static readonly DateTimeOffset At = DateTimeOffset.FromUnixTimeSeconds(1614265330);

    private static IncomingNotification Note(string signature, string body = Body, string timestamp = "1614265330") => new(body,
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["webhook-id"] = "msg_p5jXN8AQM9LWM0D4loKWxJek", ["webhook-timestamp"] = timestamp, ["webhook-signature"] = signature,
        }, null);

    [Fact]
    public void Accepts_the_standard_webhooks_test_vector()
    {
        Assert.True(YocoGateway.VerifySignature(Note("v1,g0hM9SsE+OTPJTGt/tmIKtSyZlE3uFJELVlNIOLJ1OE="), Secret, At, out var reason), reason);
        // Several signatures (key rotation): any match is enough.
        Assert.True(YocoGateway.VerifySignature(Note("v1,bm9wZQ== v1,g0hM9SsE+OTPJTGt/tmIKtSyZlE3uFJELVlNIOLJ1OE="), Secret, At, out _));
    }

    [Fact]
    public void Rejects_bad_signatures_changed_bodies_and_old_timestamps()
    {
        const string good = "v1,g0hM9SsE+OTPJTGt/tmIKtSyZlE3uFJELVlNIOLJ1OE=";
        Assert.False(YocoGateway.VerifySignature(Note(good, """{"test": 1}"""), Secret, At, out _));
        Assert.False(YocoGateway.VerifySignature(Note("v1,bm9wZQ=="), Secret, At, out _));
        Assert.False(YocoGateway.VerifySignature(Note("not-base64"), Secret, At, out _));
        Assert.False(YocoGateway.VerifySignature(Note(good), Secret, At.AddMinutes(6), out var reason));
        Assert.Contains("Timestamp", reason);
    }

    [Fact]
    public void Reads_the_order_from_a_signed_payment_succeeded_event()
    {
        var orderId = Guid.NewGuid();
        var body = """{"id":"evt_1","type":"payment.succeeded","payload":{"id":"p_123","amount":129900,"currency":"ZAR","status":"succeeded","metadata":{"orderId":"ORDER","checkoutId":"ch_9"}}}""".Replace("ORDER", orderId.ToString("N"));
        var key = Convert.FromBase64String(Secret[6..]);
        var signature = "v1," + Convert.ToBase64String(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes($"msg_1.1614265330.{body}")));
        var note = new IncomingNotification(body, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["webhook-id"] = "msg_1", ["webhook-timestamp"] = "1614265330", ["webhook-signature"] = signature,
        }, null);

        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(At);
        var result = new YocoGateway(null!, clock).Verify(note, Secret);
        Assert.Equal(NotificationOutcome.Paid, result.Outcome);
        Assert.Equal(orderId, result.OrderId);
        Assert.Equal(129_900, result.AmountCents);
        Assert.Equal("p_123", result.ExternalId);
        Assert.Equal("ch_9", result.CheckoutReference);
    }
}

public class OzowTests
{
    private static readonly Dictionary<string, string> Credentials = new() { ["site_code"] = "TST-TST-001", ["private_key"] = "PrivKey123", ["api_key"] = "k" };

    [Fact]
    public void Hash_skips_empty_values_and_lowercases_before_hashing()
    {
        var expected = Convert.ToHexStringLower(SHA512.HashData(Encoding.UTF8.GetBytes("abcdefprivkey")));
        Assert.Equal(expected, OzowGateway.Hash(["ABC", "", "def", null!], "PrivKey"));
    }

    private static string Notification(Guid orderId, string amount, string status, string? privateKey = null)
    {
        string[] keys = ["SiteCode", "TransactionId", "TransactionReference", "Amount", "Status", "Optional1", "Optional2", "Optional3", "Optional4", "Optional5", "CurrencyCode", "IsTest", "StatusMessage"];
        var values = new Dictionary<string, string>
        {
            ["SiteCode"] = "TST-TST-001", ["TransactionId"] = "tx-42", ["TransactionReference"] = orderId.ToString("N"), ["Amount"] = amount,
            ["Status"] = status, ["Optional1"] = "store", ["CurrencyCode"] = "ZAR", ["IsTest"] = "true", ["StatusMessage"] = "",
        };
        var hash = OzowGateway.Hash(keys.Select(k => values.GetValueOrDefault(k, "")), privateKey ?? Credentials["private_key"]);
        return string.Join('&', values.Select(kv => $"{kv.Key}={Uri.EscapeDataString(kv.Value)}")) + "&Hash=" + hash.ToUpperInvariant();
    }

    private static VerifiedNotification Verify(string body) =>
        new OzowGateway(null!).Verify(new IncomingNotification(body, new Dictionary<string, string>(), null), Credentials);

    [Fact]
    public void Accepts_a_complete_notification_with_a_valid_hash()
    {
        var orderId = Guid.NewGuid();
        var result = Verify(Notification(orderId, "1299.00", "Complete"));
        Assert.Equal(NotificationOutcome.Paid, result.Outcome);
        Assert.Equal(orderId, result.OrderId);
        Assert.Equal(129_900, result.AmountCents);
        Assert.Equal("tx-42", result.ExternalId);
    }

    [Fact]
    public void Rejects_a_bad_hash_and_ignores_unfinished_payments()
    {
        Assert.Equal(NotificationOutcome.Rejected, Verify(Notification(Guid.NewGuid(), "1299.00", "Complete", privateKey: "wrong")).Outcome);
        Assert.Equal(NotificationOutcome.Rejected, Verify(Notification(Guid.NewGuid(), "1299.00", "Complete").Replace("Amount=1299.00", "Amount=1.00")).Outcome);
        Assert.Equal(NotificationOutcome.NotPaid, Verify(Notification(Guid.NewGuid(), "1299.00", "Cancelled")).Outcome);
    }
}
