using System.Net;
using System.Net.Http.Headers;

using SolventiusHarness.Core;

namespace SolventiusHarness.Tests;

public class RateLimitTests
{
    private static HttpResponseMessage TooMany()
    {
        return new HttpResponseMessage(HttpStatusCode.TooManyRequests);
    }

    [Theory]
    [InlineData(429, true)]
    [InlineData(503, true)]
    [InlineData(529, true)]
    [InlineData(500, false)]
    [InlineData(400, false)]
    [InlineData(null, false)]
    public void Busy_and_overloaded_answers_are_temporary(int? status, bool temporary)
    {
        Assert.Equal(temporary, RateLimit.IsTemporary(status));
    }

    [Theory]
    [InlineData(0, 2)]
    [InlineData(1, 4)]
    [InlineData(2, 8)]
    public void Without_a_server_hint_the_wait_doubles_from_two_seconds(int attempt, int seconds)
    {
        Assert.Equal(TimeSpan.FromSeconds(seconds), RateLimit.WaitFor(null, attempt));
    }

    [Fact]
    public void A_server_hint_replaces_the_backoff()
    {
        Assert.Equal(TimeSpan.FromSeconds(7), RateLimit.WaitFor(TimeSpan.FromSeconds(7), 2));
    }

    [Fact]
    public void Retry_after_header_in_seconds_is_read()
    {
        using var resp = TooMany();
        resp.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(12));

        Assert.Equal(TimeSpan.FromSeconds(12), RateLimit.RetryAfter(resp, ""));
    }

    [Fact]
    public void Retry_after_header_with_a_past_date_means_no_wait()
    {
        using var resp = TooMany();
        resp.Headers.RetryAfter = new RetryConditionHeaderValue(DateTimeOffset.UtcNow.AddMinutes(-5));

        Assert.Equal(TimeSpan.Zero, RateLimit.RetryAfter(resp, ""));
    }

    [Fact]
    public void Retry_delay_in_the_body_is_read()
    {
        using var resp = TooMany();

        Assert.Equal(TimeSpan.FromSeconds(34.5), RateLimit.RetryAfter(resp, "[{\"error\":{\"details\":[{\"retryDelay\": \"34.5s\"}]}}]"));
    }

    [Fact]
    public void No_hint_gives_null()
    {
        using var resp = TooMany();

        Assert.Null(RateLimit.RetryAfter(resp, "{\"error\":\"slow down\"}"));
    }

    [Fact]
    public void Failure_keeps_status_and_body_and_the_hint()
    {
        using var resp = TooMany();
        resp.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(3));

        var result = RateLimit.Failure(resp, "busy");

        Assert.Equal(429, result.Status);
        Assert.Equal("HTTP 429: busy", result.Error);
        Assert.Equal(TimeSpan.FromSeconds(3), result.RetryAfter);
    }

    [Fact]
    public void Oversized_retry_delay_in_body_does_not_throw()
    {
        using var resp = TooMany();

        var wait = RateLimit.RetryAfter(resp, "{\"retryDelay\":\"999999999999999999999s\"}");

        Assert.NotNull(wait);
        Assert.True(wait > TimeSpan.FromMinutes(1));
    }
}
