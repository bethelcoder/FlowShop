using Flowshop.BuildingBlocks.Messaging;

namespace Flowshop.BuildingBlocks.Email;

/// <summary>
/// Command: send one email. Any module can queue it in its own outbox; the Notifications module
/// delivers it. Emails therefore survive restarts and SMTP outages (they are retried).
/// </summary>
[MessageType("notifications.send-email.v1")]
public sealed record SendEmail(string To, string Subject, string TextBody, string? HtmlBody = null) : IMessage;
