// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using System.Threading.RateLimiting;
using Microsoft.Extensions.Options;
using Veriqa.Core.AuthServer.Configuration;
using Veriqa.Core.AuthServer.Configuration.Resolution;

namespace Veriqa.Core.AuthServer.DeviceAuthorization;

/// <summary>
/// The limit on device authorization requests — the <see cref="RateLimitOptions.DeviceAuthorizationPolicyName"/>
/// policy: a fixed window, one bucket for the whole instance. The rate limiting middleware cannot apply it,
/// because OpenIddict answers the request inside the authentication middleware, before the limiter runs, so
/// the handler of the request asks here instead. Counters are in-process, as those of the other policies.
/// </summary>
internal sealed class DeviceAuthorizationRateLimiter : IDisposable
{
    /// <summary>
    /// Window of the policy — the wait stated when the limiter names none.
    /// </summary>
    private readonly TimeSpan _window;

    /// <summary>
    /// Fixed-window limiter of the policy.
    /// </summary>
    private readonly FixedWindowRateLimiter _limiter;

    /// <summary>
    /// Creates the limiter from the configured limit and window.
    /// </summary>
    /// <param name="options">Rate limiting settings.</param>
    public DeviceAuthorizationRateLimiter(IOptions<RateLimitOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);

        // Read from the core level once, as the endpoint policies are: the bucket belongs to the whole
        // instance, so no tenant or application level can own its size.
        var rateLimitCore = RateLimitCoreValues.Declare(options.Value);
        _window = TimeSpan.FromSeconds(rateLimitCore.Read(RateLimitConfigKeys.DeviceAuthorizationWindowSeconds));
        _limiter = new FixedWindowRateLimiter(new FixedWindowRateLimiterOptions
        {
            PermitLimit = rateLimitCore.Read(RateLimitConfigKeys.DeviceAuthorizationPermitLimit),
            Window = _window,
            QueueLimit = 0
        });
    }

    /// <summary>
    /// Takes one permit for a device authorization request.
    /// </summary>
    /// <param name="retryAfter">When refused, the time to wait before the next request; otherwise zero.</param>
    /// <returns>true — the request is within the limit.</returns>
    public bool TryAcquire(out TimeSpan retryAfter)
    {
        using var lease = _limiter.AttemptAcquire();

        if (lease.IsAcquired)
        {
            retryAfter = TimeSpan.Zero;
            return true;
        }

        if (!lease.TryGetMetadata(MetadataName.RetryAfter, out retryAfter) || retryAfter <= TimeSpan.Zero)
        {
            retryAfter = _window;
        }

        return false;
    }

    /// <inheritdoc />
    public void Dispose() => _limiter.Dispose();
}
