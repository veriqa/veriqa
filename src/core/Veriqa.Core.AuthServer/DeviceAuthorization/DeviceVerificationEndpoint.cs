// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Antiforgery;
using Veriqa.Core.AuthServer.Constants;
using Veriqa.Core.AuthServer.Endpoints;
using Veriqa.Core.AuthServer.HopMode;
using Veriqa.Core.ChannelAdapter.UI;

namespace Veriqa.Core.AuthServer.DeviceAuthorization;

/// <summary>
/// Verification address of a sign-in started by a device (RFC 8628 §3.3): the address of the QR code of the
/// device and the page the code is typed on. OpenIddict has validated the code by the time a request gets
/// here; what it is answered by is <see cref="DeviceCodeVerification"/>.
/// </summary>
internal static class DeviceVerificationEndpoint
{
    /// <summary>
    /// Registers the address (GET) and the submission of the typed code (POST).
    /// </summary>
    /// <param name="endpoints">Endpoint route builder.</param>
    /// <param name="rateLimitPolicyName">
    /// Rate limiting policy name. The two methods share one budget: a code can be guessed by either.
    /// </param>
    /// <returns>The route builder for chaining.</returns>
    public static IEndpointRouteBuilder MapDeviceVerificationEndpoint(
        this IEndpointRouteBuilder endpoints,
        string rateLimitPolicyName)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrEmpty(rateLimitPolicyName);

        endpoints.MapGet(OidcEndpoints.DeviceVerification, HandleOpenAsync)
            .RequireRateLimiting(rateLimitPolicyName);
        endpoints.MapPost(OidcEndpoints.DeviceVerification, HandleSubmitAsync)
            .RequireRateLimiting(rateLimitPolicyName);

        return endpoints;
    }

    /// <summary>
    /// Opens the address: with the code of the QR — on to the channels, without one — the page to type it on.
    /// </summary>
    /// <param name="httpContext">Current request.</param>
    /// <param name="resolvePages">Pages of the hop route.</param>
    /// <param name="verification">The answer to a presented code.</param>
    /// <returns>A redirect to the hop route, or a page.</returns>
    private static async Task<IResult> HandleOpenAsync(
        HttpContext httpContext,
        HopResolvePages resolvePages,
        DeviceCodeVerification verification)
    {
        CorePageCaching.Forbid(httpContext.Response);

        // A preview gets the neutral page of the hop route (SPEC-025 HOP-072a), and before the code is looked
        // at, so the answer does not tell a live code from a dead one.
        if (HopRequestClassifier.Classify(httpContext.Request.Headers) is HopRequestKind.Preview)
        {
            return await resolvePages.NeutralPageAsync(httpContext, httpContext.RequestAborted);
        }

        return string.IsNullOrWhiteSpace(httpContext.GetOpenIddictServerRequest()?.UserCode)
            ? await verification.EntryPageAsync(httpContext, codeRefused: false)
            : await verification.AnswerCodeAsync(httpContext, isFormPost: false);
    }

    /// <summary>
    /// Takes the typed code: the same answer the code of the address gets.
    /// </summary>
    /// <param name="httpContext">Current request.</param>
    /// <param name="antiforgery">AntiForgery service.</param>
    /// <param name="verification">The answer to a presented code.</param>
    /// <returns>A redirect to the hop route, or a page.</returns>
    private static async Task<IResult> HandleSubmitAsync(
        HttpContext httpContext,
        IAntiforgery antiforgery,
        DeviceCodeVerification verification)
    {
        CorePageCaching.Forbid(httpContext.Response);

        // SPEC-007 §6.2: the form is accepted only from the page of this site.
        if (await AuthorizeCallbackEndpoint.ValidateAntiforgeryAsync(httpContext, antiforgery) is { } refusal)
        {
            return refusal;
        }

        return await verification.AnswerCodeAsync(httpContext, isFormPost: true);
    }
}
