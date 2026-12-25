// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using System.Net;
using StackExchange.Redis;
using Veriqa.Core.AuthServer.Constants;

namespace Veriqa.Core.AuthServer.Host;

/// <summary>
/// Startup warning of this host (SPEC-046 R16): the keys of ASP.NET Core Data Protection are kept in the Redis
/// the transactions are stored in, and no certificate encrypts them. Whoever reads that Redis then reads both
/// the protected values and the keys that restore them. Registered by the host only when that is the case; it
/// does not depend on the transaction encryption, since the key ring protects stored values without it as well.
/// </summary>
/// <remarks>
/// The warning belongs to this host rather than to the core: only the host knows the two connection strings. A
/// host embedding the auth server tells the core neither of them.
/// </remarks>
internal sealed class DataProtectionKeyRingStartupWarning : IHostedService
{
    /// <summary>
    /// Logger.
    /// </summary>
    private readonly ILogger<DataProtectionKeyRingStartupWarning> _logger;

    /// <summary>
    /// Configuration key of the connection string the key ring is kept with.
    /// </summary>
    private readonly string _connectionStringKey;

    /// <summary>
    /// Creates the warning.
    /// </summary>
    /// <param name="logger">Logger.</param>
    /// <param name="connectionStringKey">Configuration key of the connection string the key ring is kept with.</param>
    public DataProtectionKeyRingStartupWarning(
        ILogger<DataProtectionKeyRingStartupWarning> logger,
        string connectionStringKey)
    {
        _logger = logger;
        _connectionStringKey = connectionStringKey;
    }

    /// <summary>
    /// Whether two Redis connection strings name at least one common server. A server named without a port is
    /// the same as one named with the default port; host names are compared ignoring case. Neither string
    /// reaches a message: both carry credentials.
    /// </summary>
    /// <param name="first">First connection string.</param>
    /// <param name="second">Second connection string.</param>
    /// <returns>true when a server of one string is a server of the other.</returns>
    public static bool ShareServer(string first, string second)
    {
        var servers = ServersOf(first);

        return ServersOf(second).Overlaps(servers);
    }

    /// <summary>
    /// Writes the warning.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A completed task.</returns>
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _logger.LogWarning(
            "The Data Protection keys are kept in the same Redis as the transactions ('{ConnectionStringKey}' names "
            + "a server of the transaction store), and no certificate encrypts them ('{CertificateBase64Key}', "
            + "'{CertificatePathKey}'). Whoever reads that Redis reads the protected values together with the keys "
            + "that restore them. Set a certificate, or keep the keys in another Redis or in a directory.",
            _connectionStringKey,
            InfrastructureConfigConstants.DataProtectionCertificateBase64Key,
            InfrastructureConfigConstants.DataProtectionCertificatePathKey);

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>
    /// Servers a connection string names, each as host and port with the default port filled in.
    /// </summary>
    /// <param name="connectionString">Redis connection string.</param>
    /// <returns>Servers of the string.</returns>
    private static HashSet<string> ServersOf(string connectionString)
    {
        var options = ConfigurationOptions.Parse(connectionString, ignoreUnknown: true);
        options.SetDefaultPorts();

        return options.EndPoints
            .Select(static endPoint => endPoint switch
            {
                DnsEndPoint dns => $"{dns.Host}:{dns.Port}",
                IPEndPoint ip => $"{ip.Address}:{ip.Port}",
                _ => endPoint.ToString() ?? string.Empty
            })
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }
}
