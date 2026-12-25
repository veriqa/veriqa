// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

namespace Veriqa.Core.TransactionEngine.Identity;

/// <summary>
/// What <see cref="ISubjectPseudonymCalculator"/> calculates a pseudonym from. It carries the real
/// identifier of the user, so it must not be written to a log.
/// </summary>
/// <param name="TenantId">Tenant of the application; null — none is stated.</param>
/// <param name="ApplicationId">Identifier of the application (OIDC <c>client_id</c>).</param>
/// <param name="Group">
/// Name of the group the application shares its pseudonyms with; null — the application is in no group and
/// has pseudonyms of its own.
/// </param>
/// <param name="ChannelType">Type of the channel the user confirmed in.</param>
/// <param name="ChannelUserId">Real identifier of the user in that channel.</param>
public sealed record SubjectPseudonymRequest(
    string? TenantId,
    string ApplicationId,
    string? Group,
    string ChannelType,
    string ChannelUserId);
