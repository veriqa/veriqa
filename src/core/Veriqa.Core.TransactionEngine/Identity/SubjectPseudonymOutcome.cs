// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

namespace Veriqa.Core.TransactionEngine.Identity;

/// <summary>
/// Decision of <see cref="SubjectPseudonymService"/> about the <c>sub</c> of a transaction.
/// </summary>
internal abstract record SubjectPseudonymOutcome
{
    /// <summary>
    /// The subject of the resolved identity is issued as it is.
    /// </summary>
    public sealed record AsIs : SubjectPseudonymOutcome;

    /// <summary>
    /// A pseudonym is issued.
    /// </summary>
    /// <param name="Subject">The pseudonym.</param>
    /// <param name="IsBuiltIn">Whether the shipped calculation made it, rather than the one of the integrator.</param>
    /// <param name="Scope">Application or group the pseudonym is for.</param>
    public sealed record Pseudonym(string Subject, bool IsBuiltIn, SubjectPseudonymScope Scope)
        : SubjectPseudonymOutcome;

    /// <summary>
    /// A pseudonym is due and cannot be calculated, so nothing is issued: the real identifier never takes
    /// its place (SPEC-046 L53).
    /// </summary>
    /// <param name="Reason">Why the pseudonym cannot be calculated.</param>
    public sealed record Refused(SubjectPseudonymRefusal Reason) : SubjectPseudonymOutcome;
}

/// <summary>
/// Why a pseudonym that is due cannot be calculated (SPEC-046 L53).
/// </summary>
internal enum SubjectPseudonymRefusal
{
    /// <summary>
    /// The pseudonym settings of the application cannot be used.
    /// </summary>
    InvalidSettings = 0,

    /// <summary>
    /// No master key is set.
    /// </summary>
    MasterKeyMissing = 1,

    /// <summary>
    /// The calculation failed, returned an empty value or threw.
    /// </summary>
    CalculatorFailed = 3
}
