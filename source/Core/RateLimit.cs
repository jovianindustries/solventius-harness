using System.Globalization;
using System.Text.RegularExpressions;

using SolventiusHarness.Backend;
using SolventiusHarness.UI;

namespace SolventiusHarness.Core;

public static class RateLimit
{
    public const int MaxRetries = 3;
    private const int TooManyRequests = 429;
    private const int ServiceUnavailable = 503;
    private const int Overloaded = 529;
    private static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(60);

    public static bool IsTemporary(int? status)
    {
        return status is TooManyRequests or ServiceUnavailable or Overloaded;
    }

    public static async Task<ChatResult> SendAsync(IInferenceBackend inference, HttpClient httpClient, ChatRequest request, ModelThinking? thinking, IUserInterface ui, string busyLabel, CancellationToken ct, IChatStream? stream = null)
    {
        for (int attempt = 0; ; attempt++)
        {
            ChatResult result = await inference.SendChatAsync(httpClient, request, thinking, ct, stream);
            if (!IsTemporary(result.Status))
            {
                return result;
            }

            TimeSpan wait = WaitFor(result.RetryAfter, attempt);
            if (attempt == MaxRetries || wait > MaxWait || IsDailyQuota(result.Error))
            {
                return result with { Error = LimitMessage(result) };
            }

            string reason = result.Status == TooManyRequests ? "Rate limited" : "Server busy";
            ui.ShowBusy($"{reason}, waiting {Math.Ceiling(wait.TotalSeconds)} s");
            try
            {
                await Task.Delay(wait, ct);
            }
            finally
            {
                ui.ShowBusy(busyLabel);
            }
            (stream as ReplyStream)?.ResetStart();
        }
    }

    public static ChatResult Failure(HttpResponseMessage resp, string text)
    {
        int status = (int)resp.StatusCode;
        return new ChatResult(null, $"HTTP {status}: {text}", status, null, null, ContextLimit.IsExceeded(status, text), RetryAfter(resp, text));
    }

    public static TimeSpan? RetryAfter(HttpResponseMessage resp, string text)
    {
        if (resp.Headers.RetryAfter?.Delta is { } delta)
        {
            return delta > TimeSpan.Zero ? delta : TimeSpan.Zero;
        }
        if (resp.Headers.RetryAfter?.Date is { } date)
        {
            TimeSpan left = date - DateTimeOffset.UtcNow;
            return left > TimeSpan.Zero ? left : TimeSpan.Zero;
        }

        Match match = Regex.Match(text, "\"retryDelay\"\\s*:\\s*\"(\\d+(?:\\.\\d+)?)s\"");
        if (!match.Success)
        {
            return null;
        }
        if (!double.TryParse(match.Groups[1].Value, CultureInfo.InvariantCulture, out double seconds)
            || double.IsNaN(seconds)
            || double.IsInfinity(seconds)
            || seconds > TimeSpan.MaxValue.TotalSeconds)
        {
            return TimeSpan.MaxValue;
        }
        return TimeSpan.FromSeconds(seconds);
    }

    public static TimeSpan WaitFor(TimeSpan? retryAfter, int attempt)
    {
        return retryAfter ?? TimeSpan.FromSeconds(2 << attempt);
    }

    private static bool IsDailyQuota(string? error)
    {
        return error?.Contains("PerDay", StringComparison.OrdinalIgnoreCase) == true;
    }

    private static string LimitMessage(ChatResult result)
    {
        if (result.Status is ServiceUnavailable or Overloaded)
        {
            return $"Server busy (HTTP {result.Status}). Try again later, or pick another model with /model.";
        }

        bool freeTier = result.Error?.Contains("free_tier", StringComparison.OrdinalIgnoreCase) == true
            || result.Error?.Contains("FreeTier", StringComparison.OrdinalIgnoreCase) == true;
        return freeTier
            ? "Free-tier limit reached. Try again later, or pick another model with /model."
            : "Rate limit reached (HTTP 429). Try again later, or pick another model with /model.";
    }
}
