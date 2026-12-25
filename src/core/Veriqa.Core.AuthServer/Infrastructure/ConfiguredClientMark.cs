// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using System.Collections.Immutable;
using System.Text.Json;

using OpenIddict.Abstractions;

namespace Veriqa.Core.AuthServer.Infrastructure;

/// <summary>
/// Mark of an OpenIddict application record registered from the <c>Veriqa:OpenIddict:Clients</c> section
/// (SPEC-002 §8.3). It lives in the custom properties of the record — the place OpenIddict reserves for
/// data of the application that OpenIddict itself does not read — and is what tells such a record from one
/// the integrator created through <see cref="IOpenIddictApplicationManager"/>.
/// </summary>
internal static class ConfiguredClientMark
{
    /// <summary>
    /// Name of the custom property. Stored in the database of the deployment, so it must not change.
    /// </summary>
    private const string PropertyName = "veriqa:configured_client";

    /// <summary>
    /// Value of the custom property; only its presence is read.
    /// </summary>
    private static readonly JsonElement PropertyValue = JsonSerializer.SerializeToElement(true);

    /// <summary>
    /// Puts the mark on the descriptor of a client built from its configuration entry.
    /// </summary>
    /// <param name="descriptor">Descriptor to mark.</param>
    public static void Set(OpenIddictApplicationDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);

        descriptor.Properties[PropertyName] = PropertyValue;
    }

    /// <summary>
    /// Whether the custom properties of a record carry the mark.
    /// </summary>
    /// <param name="properties">Custom properties of the application record.</param>
    /// <returns><see langword="true"/> when the record was registered from the section.</returns>
    public static bool IsSetIn(ImmutableDictionary<string, JsonElement> properties)
    {
        ArgumentNullException.ThrowIfNull(properties);

        return properties.ContainsKey(PropertyName);
    }
}
