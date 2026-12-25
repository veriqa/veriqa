// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

namespace Veriqa.Core.TransactionEngine.Identity;

/// <summary>
/// Pseudonym settings of one application as <see cref="SubjectPseudonymSettingsReader"/> read them.
/// </summary>
/// <param name="State">Whether the application receives pseudonyms.</param>
/// <param name="Group">
/// Name of the group of the application; null — the application is in no group, or the name cannot be used.
/// </param>
internal sealed record SubjectPseudonymSettings(SubjectPseudonymState State, string? Group)
{
    /// <summary>
    /// The scope a pseudonym of the application is calculated for (SPEC-046 R3).
    /// </summary>
    /// <param name="applicationId">Identifier of the application (OIDC <c>client_id</c>).</param>
    /// <returns>The group where one is set, the application itself otherwise.</returns>
    public SubjectPseudonymScope ScopeOf(string applicationId) => SubjectPseudonymScope.Of(Group, applicationId);
}

/// <summary>
/// Whether an application receives pseudonyms.
/// </summary>
internal enum SubjectPseudonymState
{
    /// <summary>
    /// The application receives the identifier of the user in the channel.
    /// </summary>
    Disabled = 0,

    /// <summary>
    /// The application receives pseudonyms.
    /// </summary>
    Enabled = 1,

    /// <summary>
    /// The settings of the application cannot be used. Nothing is issued to it until they are corrected:
    /// taking them for "disabled" would disclose the real identifier (SPEC-046 C21).
    /// </summary>
    Invalid = 2
}

/// <summary>
/// The scope one user has one pseudonym in: a group of applications, or a single application.
/// </summary>
/// <param name="IsGroup">
/// Whether the scope is a group. A group and an application of the same name are different scopes.
/// </param>
/// <param name="Name">Name of the group, or identifier of the application.</param>
internal readonly record struct SubjectPseudonymScope(bool IsGroup, string Name)
{
    /// <summary>
    /// The scope of an application: its group when it has one, the application itself otherwise.
    /// </summary>
    /// <param name="group">Name of the group; null — the application is in no group.</param>
    /// <param name="applicationId">Identifier of the application (OIDC <c>client_id</c>).</param>
    /// <returns>Scope of the pseudonym.</returns>
    public static SubjectPseudonymScope Of(string? group, string applicationId) =>
        group is null
            ? new SubjectPseudonymScope(IsGroup: false, applicationId)
            : new SubjectPseudonymScope(IsGroup: true, group);
}
