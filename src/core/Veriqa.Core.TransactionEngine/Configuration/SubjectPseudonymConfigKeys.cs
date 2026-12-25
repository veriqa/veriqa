// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using Veriqa.Core.Configuration;
using Veriqa.Core.TransactionEngine.Identity;

namespace Veriqa.Core.TransactionEngine.Configuration;

/// <summary>
/// Settings of the pseudonyms an application receives in <c>sub</c> in place of the identifier of the
/// user in the channel (SPEC-046 R2, R3). They live at the application level only. A value that cannot be
/// used refuses the resolution: no other value may stand in for it, because the substitute would hand the
/// application the real identifier (SPEC-046 C21). <see cref="SubjectPseudonymSettingsReader"/> is the one
/// place that resolves them.
/// </summary>
internal static class SubjectPseudonymConfigKeys
{
    /// <summary>
    /// Address of the switch inside the record of an application.
    /// </summary>
    public const string EnabledAddress = "SubjectPseudonym:Enabled";

    /// <summary>
    /// Address of the group name inside the record of an application.
    /// </summary>
    private const string GroupAddress = "SubjectPseudonym:Group";

    /// <summary>
    /// The record of an application in the host configuration, as a report names the place to correct a
    /// value at.
    /// </summary>
    private const string ClientEntryAddress = "Veriqa:OpenIddict:Clients:<n>:";

    /// <summary>
    /// Catalog of the declarations of this owner. It is initialized before the declarations that fill
    /// it, which is the order the initializers of this class run in.
    /// </summary>
    private static readonly ConfigKeyCatalog Declared = new();

    /// <summary>
    /// Domain of the switch. It admits both values: what it adds is the policy, and the place in the
    /// snapshot report, which covers only keys that declare a domain — without one a value that does not
    /// read into the type would go unreported.
    /// </summary>
    private static readonly ConfigValueDomain<bool> EnabledDomain = new(
        static _ => true,
        "true or false",
        ClientEntryAddress + EnabledAddress,
        ConfigValueRejectionPolicy.RefuseResolution);

    /// <summary>
    /// Domain of the group name. Two names that differ only by a space at an edge read as one group and
    /// give every user two pseudonyms, so such a name is refused rather than trimmed.
    /// </summary>
    private static readonly ConfigValueDomain<string?> GroupDomain = new(
        static name => string.IsNullOrEmpty(name)
            || !(char.IsWhiteSpace(name[0]) || char.IsWhiteSpace(name[^1])),
        "a name without whitespace at either edge",
        ClientEntryAddress + GroupAddress,
        ConfigValueRejectionPolicy.RefuseResolution);

    /// <summary>
    /// <c>SubjectPseudonym.Enabled</c> — whether the application receives pseudonyms. Not stated — it does
    /// not.
    /// </summary>
    public static ConfigKey<bool> Enabled { get; } = Declared
        .Of<bool>("SubjectPseudonym.Enabled")
        .At(ConfigLevel.Application, EnabledAddress)
        .Domain(EnabledDomain)
        .Declare();

    /// <summary>
    /// <c>SubjectPseudonym.Group</c> — name of the group whose applications receive the same pseudonym of
    /// one user. Not stated or blank — the application is on its own.
    /// </summary>
    public static ConfigKey<string?> Group { get; } = Declared
        .Text("SubjectPseudonym.Group")
        .At(ConfigLevel.Application, GroupAddress)
        .BlankIsUnstated()
        .Domain(GroupDomain)
        .Declare();

    /// <summary>
    /// Declarations of this owner — what the one registrar of the deployment declares and binds.
    /// </summary>
    public static ConfigKeyCatalog Catalog => Declared;
}
