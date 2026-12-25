// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using System.Globalization;
using Veriqa.Core.AuthServer.Configuration;

namespace Veriqa.Core.AuthServer.Infrastructure;

/// <summary>
/// The <c>429</c> answer of an OAuth endpoint whose limit is checked by its own code rather than by the rate
/// limiting middleware. Written to the response directly: OpenIddict maps every error code it knows to
/// another status, so an answer returned through it could not be a 429.
/// </summary>
internal static class OAuthRateLimitResponse
{
    /// <summary>
    /// Writes the answer: <c>Retry-After</c>, the no-cache headers of RFC 6749 §5.2 and the same body the
    /// middleware answers the token endpoint with.
    /// </summary>
    /// <param name="httpContext">HTTP context of the refused request.</param>
    /// <param name="retryAfterSeconds">Seconds to wait before the next request.</param>
    /// <returns>Completion task.</returns>
    public static Task WriteAsync(HttpContext httpContext, int retryAfterSeconds)
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        var response = httpContext.Response;
        response.StatusCode = StatusCodes.Status429TooManyRequests;
        response.Headers.RetryAfter = retryAfterSeconds.ToString(CultureInfo.InvariantCulture);
        response.Headers.CacheControl = "no-store";
        response.Headers.Pragma = "no-cache";
        response.ContentType = "application/json; charset=UTF-8";

        return response.WriteAsync(RateLimitOptions.TokenRateLimitErrorJson, httpContext.RequestAborted);
    }
}
