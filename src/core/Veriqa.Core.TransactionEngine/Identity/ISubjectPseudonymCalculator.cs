// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using Veriqa.Core.TransactionEngine.Common;

namespace Veriqa.Core.TransactionEngine.Identity;

/// <summary>
/// Calculates the pseudonym an application receives in <c>sub</c> instead of the identifier of the user in
/// the channel (SPEC-046 C25). The shipped implementation derives it from the master key of the
/// installation; register your own to calculate it with your own key or service.
/// </summary>
/// <remarks>
/// <para>
/// It is called only for an application with pseudonyms on, and only when the subject of the resolved
/// identity is the identifier of the user in the channel: a subject your own identity resolution returned
/// is issued as it is.
/// </para>
/// <para>
/// Answer the same value to the same request. The calculation runs at every issuance and the answer is not
/// stored, so a value that changes makes one person a new user of the application.
/// </para>
/// <para>
/// A failed result, an empty value or an exception refuses the issuance: the real identifier is never
/// issued in place of the pseudonym. Only the code of the failed result or the type of the exception is
/// logged, so do not put identifiers into the code.
/// </para>
/// <para>
/// The implementation may be registered with any lifetime: it is resolved from the scope of the operation.
/// </para>
/// </remarks>
public interface ISubjectPseudonymCalculator
{
    /// <summary>
    /// Calculates the pseudonym of a user for an application.
    /// </summary>
    /// <param name="request">Who the pseudonym is for, and for which application.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The value of <c>sub</c>, or an error when it cannot be calculated.</returns>
    Task<Result<string>> CalculateAsync(
        SubjectPseudonymRequest request,
        CancellationToken cancellationToken = default);
}
