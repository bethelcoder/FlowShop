using System.Net;
using System.Text;

namespace Flowshop.BuildingBlocks.Email;

/// <summary>Builds simple, safe emails: every piece of text is HTML-encoded; links must be http(s).</summary>
public static class EmailLayout
{
    public static SendEmail Build(string to, string subject, IEnumerable<string> paragraphs, string? buttonText = null, string? buttonUrl = null)
    {
        var lines = paragraphs.ToList();
        if (buttonUrl is not null
            && !(Uri.TryCreate(buttonUrl, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"))
            throw new ArgumentException("Email links must be absolute http(s) URLs.", nameof(buttonUrl));

        var text = new StringBuilder();
        foreach (var line in lines) text.AppendLine(line).AppendLine();
        if (buttonUrl is not null) text.AppendLine($"{buttonText}: {buttonUrl}").AppendLine();
        text.AppendLine("— Flowshop");

        var html = new StringBuilder();
        html.Append("""<div style="font-family:Arial,Helvetica,sans-serif;max-width:560px;margin:0 auto;padding:24px;color:#171717">""");
        html.Append("""<p style="font-size:18px;font-weight:bold;color:#047857;margin:0 0 16px">Flowshop</p>""");
        foreach (var line in lines) html.Append($"""<p style="line-height:1.5">{WebUtility.HtmlEncode(line)}</p>""");
        if (buttonUrl is not null)
        {
            html.Append($"""<p style="margin:24px 0"><a href="{WebUtility.HtmlEncode(buttonUrl)}" style="background:#047857;color:#fff;padding:12px 20px;border-radius:8px;text-decoration:none;display:inline-block">{WebUtility.HtmlEncode(buttonText ?? "Open")}</a></p>""");
            html.Append($"""<p style="font-size:12px;color:#737373">Or paste this link into your browser: {WebUtility.HtmlEncode(buttonUrl)}</p>""");
        }
        html.Append("</div>");

        return new SendEmail(to, subject, text.ToString(), html.ToString());
    }
}
