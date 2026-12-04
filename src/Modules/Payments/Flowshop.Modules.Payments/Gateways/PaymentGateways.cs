using Flowshop.BuildingBlocks.Tenancy;
using Flowshop.Modules.Payments.Application;
using Flowshop.Modules.Payments.Domain;
using Microsoft.Extensions.Options;

namespace Flowshop.Modules.Payments.Gateways;

/// <summary>
/// One entry point for checkout and webhooks: loads the current store's (decrypted) credentials for a provider
/// and hands the work to that provider's gateway.
/// </summary>
public sealed class PaymentGateways(
    PaymentMethodService methods,
    ITenantContext tenant,
    PayFastGateway payFast,
    YocoGateway yoco,
    OzowGateway ozow,
    IOptions<PaymentsOptions> options)
{
    public async Task<PaymentStart> StartAsync(PaymentProvider provider, PaymentRequest request, CancellationToken ct = default)
    {
        var connection = await methods.GetConnectionAsync(provider, ct);
        if (connection is null) return new PaymentStart(PaymentStartKind.Failed, Error: "This payment method isn't available right now.");
        var (credentials, testMode) = connection.Value;
        var notifyUrl = options.Value.NotifyUrl(provider.ToString(), tenant.RequireTenantId());

        return provider switch
        {
            PaymentProvider.PayFast => payFast.Start(request, credentials, sandbox: testMode, notifyUrl),
            PaymentProvider.Yoco => await yoco.StartAsync(request, credentials, ct),
            PaymentProvider.Ozow => await ozow.StartAsync(request, credentials, testMode, notifyUrl, ct),
            PaymentProvider.BankTransfer => new PaymentStart(PaymentStartKind.Instructions, Fields:
            [
                new("Bank", credentials.GetValueOrDefault("bank_name", "")),
                new("Account holder", credentials.GetValueOrDefault("account_holder", "")),
                new("Account number", credentials.GetValueOrDefault("account_number", "")),
                new("Branch code", credentials.GetValueOrDefault("branch_code", "")),
                new("Reference", $"Order {request.OrderNumber}"),
            ]),
            _ => new PaymentStart(PaymentStartKind.Failed, Error: "Unknown payment method."),
        };
    }

    /// <summary>Checks a webhook / ITN / notify call against the store's credentials. Never trust anything not <see cref="NotificationOutcome.Paid"/>.</summary>
    public async Task<VerifiedNotification> VerifyAsync(PaymentProvider provider, IncomingNotification notification, CancellationToken ct = default)
    {
        // Disabled methods still verify: a shopper may have paid just before the merchant switched it off.
        var connection = await methods.GetConnectionAsync(provider, ct, includeDisabled: true);
        if (connection is null) return VerifiedNotification.Reject("Payment method not connected.");
        var (credentials, testMode) = connection.Value;

        return provider switch
        {
            PaymentProvider.PayFast => await payFast.VerifyAsync(notification, credentials, sandbox: testMode, options.Value.PayFastServerConfirmation, ct),
            PaymentProvider.Yoco => yoco.Verify(notification, credentials.GetValueOrDefault(PaymentMethodService.YocoWebhookSecret)),
            PaymentProvider.Ozow => ozow.Verify(notification, credentials),
            _ => VerifiedNotification.Reject("This payment method has no notifications."),
        };
    }
}
