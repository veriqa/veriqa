// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using System.Net;

namespace Veriqa.Core.AuthServer.Infrastructure;

/// <summary>
/// The trusted back-channel networks (SPEC-002 §12.1), parsed once at startup and shared by every rule that
/// lets a connection from them call the server over HTTP: the OIDC endpoints and the server APIs of the
/// core. An empty set trusts no address.
/// </summary>
internal sealed class TrustedNetworkSet
{
    /// <summary>
    /// Networks the set consists of.
    /// </summary>
    private readonly IPNetwork[] _networks;

    /// <summary>
    /// Creates the set over parsed networks.
    /// </summary>
    /// <param name="networks">Networks the set consists of.</param>
    private TrustedNetworkSet(IPNetwork[] networks) => _networks = networks;

    /// <summary>
    /// Parses the entries of the key. An entry that is not a network in CIDR notation is skipped rather than
    /// thrown on: the startup validation of the server options stops such a host with the value and the
    /// address of the key, which a parse exception here would not name.
    /// </summary>
    /// <param name="networks">Entries of the key, in CIDR notation.</param>
    /// <returns>The set of the networks the entries state.</returns>
    public static TrustedNetworkSet Parse(IReadOnlyList<string> networks)
    {
        ArgumentNullException.ThrowIfNull(networks);

        var parsed = new List<IPNetwork>(networks.Count);

        foreach (var network in networks)
        {
            if (IPNetwork.TryParse(network, out var value))
            {
                parsed.Add(value);
            }
        }

        return new TrustedNetworkSet([.. parsed]);
    }

    /// <summary>
    /// Whether the connection address belongs to one of the networks. No address — an in-process
    /// request — is not trusted. An IPv4 address a dual-stack listener reports in its IPv6-mapped form is
    /// matched against IPv4 networks by the platform itself.
    /// </summary>
    /// <param name="remoteAddress">Connection address.</param>
    /// <returns><c>true</c> — the address is trusted.</returns>
    public bool Contains(IPAddress? remoteAddress)
    {
        if (remoteAddress is null)
        {
            return false;
        }

        foreach (var network in _networks)
        {
            if (network.Contains(remoteAddress))
            {
                return true;
            }
        }

        return false;
    }
}
