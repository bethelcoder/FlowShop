using Flowshop.BuildingBlocks.Email;
using Flowshop.BuildingBlocks.Messaging;
using Flowshop.BuildingBlocks.Storage;

namespace Flowshop.UnitTests.BuildingBlocks;

public class ImageFilesTests
{
    [Fact]
    public void Detects_real_images_by_their_first_bytes()
    {
        Assert.Equal(("image/jpeg", "jpg"), ImageFiles.Detect([0xFF, 0xD8, 0xFF, 0xE0, 0, 0, 0, 0, 0, 0, 0, 0]));
        Assert.Equal(("image/png", "png"), ImageFiles.Detect([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0]));
        Assert.Equal(("image/webp", "webp"), ImageFiles.Detect("RIFF\0\0\0\0WEBP"u8));
    }

    [Fact]
    public void Rejects_anything_else_whatever_it_is_called()
    {
        Assert.Null(ImageFiles.Detect("<svg onload=alert(1)>"u8));
        Assert.Null(ImageFiles.Detect("GIF89a......"u8));
        Assert.Null(ImageFiles.Detect("RIFF\0\0\0\0WAVE"u8));
        Assert.Null(ImageFiles.Detect([]));
    }
}

public class OutboxMessageTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Failed_messages_back_off_and_are_eventually_given_up()
    {
        var message = new OutboxMessage("test.v1", "{}", Now);

        message.MarkFailed("smtp down", Now, maxAttempts: 10);
        Assert.Equal(Now.AddSeconds(30), message.NextAttemptAt);
        Assert.Null(message.ProcessedAt);

        message.MarkFailed("smtp down", Now, maxAttempts: 10);
        Assert.Equal(Now.AddSeconds(60), message.NextAttemptAt);

        for (var i = 0; i < 6; i++) message.MarkFailed("smtp down", Now, maxAttempts: 10);
        Assert.Equal(Now.AddHours(1), message.NextAttemptAt); // capped

        message.MarkFailed("smtp down", Now, maxAttempts: 10);
        message.MarkFailed("smtp down", Now, maxAttempts: 10);
        Assert.Equal(10, message.Attempts);
        Assert.Equal(Now, message.ProcessedAt);
        Assert.StartsWith("gave up:", message.LastError);
    }

    [Fact]
    public void Long_errors_are_trimmed()
    {
        var message = new OutboxMessage("test.v1", "{}", Now);
        message.MarkFailed(new string('x', 10_000), Now, maxAttempts: 10);
        Assert.Equal(2000, message.LastError!.Length);
    }
}

public class EmailLayoutTests
{
    [Fact]
    public void Text_is_html_encoded()
    {
        var email = EmailLayout.Build("a@example.com", "Hi", ["<script>alert(1)</script> & co"], "Open <b>", "https://shop.example/?a=1&b=2");
        Assert.DoesNotContain("<script>", email.HtmlBody);
        Assert.Contains("&lt;script&gt;", email.HtmlBody);
        Assert.Contains("Open &lt;b&gt;", email.HtmlBody);
        Assert.Contains("a=1&amp;b=2", email.HtmlBody);
        Assert.Contains("<script>alert(1)</script> & co", email.TextBody); // plain text stays as written
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("/relative/path")]
    [InlineData("data:text/html,hi")]
    public void Only_absolute_http_links_are_allowed(string url) =>
        Assert.Throws<ArgumentException>(() => EmailLayout.Build("a@example.com", "Hi", ["x"], "Go", url));
}
