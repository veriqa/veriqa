// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

namespace Veriqa.Core.TransactionEngine.Security;

/// <summary>
/// Names of the purposes keys are derived from the master key for (SPEC-046 L30). Each purpose has a
/// name of its own, which is what makes its key independent of the others. The name takes part in the
/// derivation, so the value of a released constant never changes.
/// </summary>
internal static class MasterKeyPurposes
{
    /// <summary>
    /// Key of the fingerprints of identifiers in the logs.
    /// </summary>
    public const string LogFingerprint = "log-fingerprint";

    /// <summary>
    /// Label of the master key (SPEC-046 C51): a value that is not secret and tells one key from another.
    /// </summary>
    public const string KeyLabel = "key-label";

    /// <summary>
    /// Key of the built-in <c>sub</c> calculation (SPEC-046 L29).
    /// </summary>
    public const string SubjectPseudonym = "subject-pseudonym";

    /// <summary>
    /// Key of the record keys of the users (SPEC-046 C24).
    /// </summary>
    public const string UserRecordKey = "user-record-key";

    /// <summary>
    /// Key of the fingerprint of the sign-in subject scope the shipped stores index pending sign-ins by
    /// (SPEC-046 R17).
    /// </summary>
    public const string SignInScopeIndex = "sign-in-scope-index";
}
