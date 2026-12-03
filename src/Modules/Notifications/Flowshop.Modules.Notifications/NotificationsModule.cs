using Flowshop.BuildingBlocks.Email;
using Flowshop.BuildingBlocks.Messaging;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MimeKit;

namespace Flowshop.Modules.Notifications;

public sealed class SmtpOptions
{
    public string Host { get; set; } = "localhost";
    public int Port { get; set; } = 1025;
    /// <summary>None (local Mailpit), StartTls (port 587) or SslOnConnect (port 465).</summary>
    public SecureSocketOptions Security { get; set; } = SecureSocketOptions.None;
    public string? UserName { get; set; }
    public string? Password { get; set; }
    public string FromAddress { get; set; } = "hello@flowshop.local";
    public string FromName { get; set; } = "Flowshop";
}

public static class NotificationsModule
{
    public static IServiceCollection AddNotificationsModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<SmtpOptions>(configuration.GetSection("Smtp"));
        services.AddMessageHandler<SendEmail, SendEmailHandler>();
        return services;
    }
}

/// <summary>Delivers queued emails. Throwing makes the outbox retry later with a growing delay.</summary>
public sealed class SendEmailHandler(IOptions<SmtpOptions> options, ILogger<SendEmailHandler> logger) : IMessageHandler<SendEmail>
{
    public async Task HandleAsync(SendEmail message, CancellationToken ct)
    {
        var smtp = options.Value;
        var mail = new MimeMessage();
        mail.From.Add(new MailboxAddress(smtp.FromName, smtp.FromAddress));
        mail.To.Add(MailboxAddress.Parse(message.To));
        mail.Subject = message.Subject;
        var body = new BodyBuilder { TextBody = message.TextBody, HtmlBody = message.HtmlBody };
        mail.Body = body.ToMessageBody();

        using var client = new SmtpClient();
        await client.ConnectAsync(smtp.Host, smtp.Port, smtp.Security, ct);
        if (!string.IsNullOrEmpty(smtp.UserName)) await client.AuthenticateAsync(smtp.UserName, smtp.Password ?? string.Empty, ct);
        await client.SendAsync(mail, ct);
        await client.DisconnectAsync(true, ct);

        logger.LogInformation("Sent email {Subject} to {Domain}", message.Subject, message.To[(message.To.IndexOf('@') + 1)..]);
    }
}
