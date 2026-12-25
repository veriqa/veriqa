// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

namespace Veriqa.Core.AuthServer.Infrastructure;

/// <summary>
/// Endpoint metadata marking a server API of the core whose transport follows the rule of the
/// server-to-server OIDC endpoints (SPEC-002 §12.1): HTTPS, or HTTP from a trusted back-channel network.
/// <see cref="ServerApiTransportSecurityHandler"/> applies the rule only to an endpoint carrying it, so
/// every other route on the same authentication scheme keeps its answer to HTTP.
/// </summary>
internal sealed class ServerApiTransportMetadata;
