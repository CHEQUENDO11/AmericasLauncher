// SPDX-License-Identifier: GPL-2.0-only
using System.Net;
using System.Net.Http;

namespace AmericasLauncher.Services;

/// <summary>The GitHub API refused a request because the request limit of this network is used up.</summary>
public sealed class GitHubRateLimitException(string message) : HttpRequestException(message);

/// <summary>
/// Turns a rate-limit answer of api.github.com into a <see cref="GitHubRateLimitException"/> that says so and when the
/// limit resets. Without a token GitHub allows 60 API requests an hour per IP address, and answers 403 or 429 after
/// that; passed on as it is, that reads like a broken link or a network fault.
/// </summary>
public sealed class GitHubRateLimitHandler : DelegatingHandler
{
    public GitHubRateLimitHandler() : base(new HttpClientHandler()) { }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var resp = await base.SendAsync(request, ct);
        if (!IsRateLimited(request, resp)) return resp;
        var message = $"GitHub's request limit for this network was reached{ResetNote(resp)}. Please try again later.";
        resp.Dispose();
        throw new GitHubRateLimitException(message);
    }

    /// <summary>429, or 403 with no requests left or a Retry-After. Any other 403 (a private repository) is passed on.</summary>
    private static bool IsRateLimited(HttpRequestMessage request, HttpResponseMessage resp)
    {
        if (!string.Equals(request.RequestUri?.Host, "api.github.com", StringComparison.OrdinalIgnoreCase)) return false;
        if (resp.StatusCode == HttpStatusCode.TooManyRequests) return true;
        if (resp.StatusCode != HttpStatusCode.Forbidden) return false;
        return resp.Headers.RetryAfter != null
            || (resp.Headers.TryGetValues("X-RateLimit-Remaining", out var left) && left.FirstOrDefault() == "0");
    }

    /// <summary>" (resets at 14:05)" from the X-RateLimit-Reset header (Unix seconds), or "" when it is missing.</summary>
    private static string ResetNote(HttpResponseMessage resp)
    {
        if (resp.Headers.TryGetValues("X-RateLimit-Reset", out var values) &&
            long.TryParse(values.FirstOrDefault(), out var unix))
            return $" (resets at {DateTimeOffset.FromUnixTimeSeconds(unix).ToLocalTime():HH:mm})";
        return "";
    }
}
