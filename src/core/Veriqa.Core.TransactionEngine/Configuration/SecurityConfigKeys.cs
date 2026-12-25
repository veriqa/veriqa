// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using Veriqa.Core.Configuration;
using Veriqa.Core.TransactionEngine.Security;

namespace Veriqa.Core.TransactionEngine.Configuration;

/// <summary>
/// Security settings of the core (SPEC-046 C22). They live at the core level only: one value per
/// installation, out of reach of a tenant and of an application.
/// </summary>
internal static class SecurityConfigKeys
{
    /// <summary>
    /// Address of the master key in the host configuration.
    /// </summary>
    public const string MasterKeyAddress = "Veriqa:Security:MasterKey";

    /// <summary>
    /// Address of the algorithm of the <c>sub</c> calculation in the host configuration.
    /// </summary>
    public const string SubjectAlgorithmAddress = "Veriqa:Security:SubjectAlgorithm";

    /// <summary>
    /// Address of the confirmation of a changed or removed master key in the host configuration.
    /// </summary>
    public const string KeyChangeConfirmationAddress = "Veriqa:Security:KeyChangeConfirmation";

    /// <summary>
    /// Address of the switch of the transaction encryption in the host configuration.
    /// </summary>
    public const string TransactionEncryptionAddress = "Veriqa:Security:TransactionEncryption";

    /// <summary>
    /// Algorithm of the <c>sub</c> calculation where the configuration states none.
    /// </summary>
    public const SubjectHashAlgorithm DefaultSubjectAlgorithm = SubjectHashAlgorithm.HmacSha256;

    /// <summary>
    /// Catalog of the declarations of this owner. It is initialized before the declarations that fill
    /// it, which is the order the initializers of this class run in.
    /// </summary>
    private static readonly ConfigKeyCatalog Declared = new();

    /// <summary>
    /// <c>Security.MasterKey</c> — the master key of the installation: random bytes in standard base64,
    /// at least <see cref="Security.MasterKeyProvider.MinimumKeyLength"/> of them after decoding. A
    /// secret without a default. The declaration puts the key into the schema of the deployment; the
    /// value is read and checked by <see cref="Security.MasterKeyProvider"/> alone.
    /// </summary>
    public static ConfigKey<string?> MasterKey { get; } = Declared
        .Text("Security.MasterKey")
        .At(ConfigLevel.Core, MasterKeyAddress)
        .Secret()
        .BlankIsUnstated()
        .Declare();

    /// <summary>
    /// Values the algorithm is stated with, as a message prints them.
    /// </summary>
    private static readonly string SubjectAlgorithmValues =
        string.Join(", ", ConfigEnumTokens.All<SubjectHashAlgorithm>());

    /// <summary>
    /// Where a correct algorithm is stated. A refusal of a value that names no algorithm prints nothing
    /// else of the domain, so the admitted values are part of this text.
    /// </summary>
    public static readonly string SubjectAlgorithmCorrectAt =
        SubjectAlgorithmAddress + ", one of: " + SubjectAlgorithmValues;

    /// <summary>
    /// Domain of the algorithm. The policy is the strict one: the shipped algorithm used in place of a
    /// mistyped one would give every user another <c>sub</c>, so such a value stops the start.
    /// </summary>
    private static readonly ConfigValueDomain<SubjectHashAlgorithm> SubjectAlgorithmDomain = new(
        static algorithm => Enum.IsDefined(algorithm),
        "one of: " + SubjectAlgorithmValues,
        SubjectAlgorithmCorrectAt,
        ConfigValueRejectionPolicy.FailStart);

    /// <summary>
    /// <c>Security.SubjectAlgorithm</c> — the algorithm of the built-in <c>sub</c> calculation, and of
    /// nothing else: the other keys and fingerprints are always HMAC-SHA-256. The running host uses the
    /// value <see cref="MasterKeyProvider.SubjectAlgorithm"/> took at startup.
    /// </summary>
    public static ConfigKey<SubjectHashAlgorithm> SubjectAlgorithm { get; } = Declared
        .Of<SubjectHashAlgorithm>("Security.SubjectAlgorithm")
        .At(ConfigLevel.Core, SubjectAlgorithmAddress)
        .EnumTokens<SubjectHashAlgorithm>()
        .Default(DefaultSubjectAlgorithm)
        .Domain(SubjectAlgorithmDomain)
        .Declare();

    /// <summary>
    /// <c>Security.KeyChangeConfirmation</c> — the confirmation that the master key or the algorithm was
    /// changed, or the key removed, on purpose (SPEC-046 L52, E54). The value comes from the message of
    /// the refused start and holds for one change. <see cref="MasterKeyStartupCheck"/> reads it once, at
    /// startup.
    /// </summary>
    public static ConfigKey<string?> KeyChangeConfirmation { get; } = Declared
        .Text("Security.KeyChangeConfirmation")
        .At(ConfigLevel.Core, KeyChangeConfirmationAddress)
        .BlankIsUnstated()
        .Declare();

    /// <summary>
    /// Domain of the switch of the transaction encryption. It admits both values: what it adds is the strict
    /// policy — a value that does not read as true or false stops the start instead of leaving the transactions
    /// unencrypted while the operator believes they are encrypted.
    /// </summary>
    private static readonly ConfigValueDomain<bool> TransactionEncryptionDomain = new(
        static _ => true,
        "true or false",
        TransactionEncryptionAddress,
        ConfigValueRejectionPolicy.FailStart);

    /// <summary>
    /// <c>Security.TransactionEncryption</c> — whether the shipped transaction stores keep the content of a
    /// record encrypted (SPEC-046 C22, R13). Off unless stated; on, it needs the master key. The running host
    /// uses the value <see cref="TransactionEncryptionSetting"/> took at startup.
    /// </summary>
    public static ConfigKey<bool> TransactionEncryption { get; } = Declared
        .Of<bool>("Security.TransactionEncryption")
        .At(ConfigLevel.Core, TransactionEncryptionAddress)
        .Default(false)
        .Domain(TransactionEncryptionDomain)
        .Declare();

    /// <summary>
    /// Declarations of this owner — what the one registrar of the deployment declares and binds.
    /// </summary>
    public static ConfigKeyCatalog Catalog => Declared;
}
