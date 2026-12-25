// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using System.Buffers.Text;
using System.Security.Cryptography;
using Veriqa.Core.TransactionEngine.Common;
using Veriqa.Core.TransactionEngine.Domain;
using Veriqa.Core.TransactionEngine.Security;

namespace Veriqa.Core.TransactionEngine.Identity;

/// <summary>
/// The shipped calculation of a pseudonym (SPEC-046 L29): an HMAC by
/// <see cref="MasterKeyProvider.SubjectAlgorithm"/>, written as base64url without padding — 43, 64 or 86
/// characters.
/// </summary>
/// <remarks>
/// <para>
/// The HMAC key is derived from the master key for <see cref="MasterKeyPurposes.SubjectPseudonym"/> and is as
/// long as the output of the algorithm. The input is a <see cref="KeyedHashInput"/> of four parts, in this
/// order:
/// </para>
/// <list type="number">
/// <item><description>the tenant as <see cref="TenantKey.Segment"/> spells it — a text part;</description></item>
/// <item><description>the kind of the scope — one byte, <c>0x01</c> for an application and <c>0x02</c> for a
/// group;</description></item>
/// <item><description>the name of the scope: the <c>client_id</c> or the name of the group — a text
/// part;</description></item>
/// <item><description>the record key of the user (<see cref="UserRecordKeys"/>) — a text part.</description></item>
/// </list>
/// <para>
/// A text part states its length and the kind is always one byte, so different parts never give the same
/// input: a group named like an application is another scope, and neither a tenant nor a name can run into
/// the next part. A permanent format: every issued <c>sub</c> depends on it, so it does not change between
/// releases.
/// </para>
/// </remarks>
internal sealed class BuiltInSubjectPseudonymCalculator : ISubjectPseudonymCalculator
{
    /// <summary>
    /// Kind of a scope that is one application.
    /// </summary>
    private const byte ApplicationScopeKind = 0x01;

    /// <summary>
    /// Kind of a scope that is a group of applications.
    /// </summary>
    private const byte GroupScopeKind = 0x02;

    /// <summary>
    /// Code of the answer given without a master key.
    /// </summary>
    private const string MasterKeyMissingCode = "master_key_missing";

    /// <summary>
    /// The master key of the installation and the algorithm of the calculation.
    /// </summary>
    private readonly MasterKeyProvider _masterKey;

    /// <summary>
    /// Record keys of the users.
    /// </summary>
    private readonly UserRecordKeys _recordKeys;

    /// <summary>
    /// Creates the calculation.
    /// </summary>
    /// <param name="masterKey">The master key of the installation.</param>
    /// <param name="recordKeys">Record keys of the users.</param>
    public BuiltInSubjectPseudonymCalculator(MasterKeyProvider masterKey, UserRecordKeys recordKeys)
    {
        _masterKey = masterKey;
        _recordKeys = recordKeys;
    }

    /// <inheritdoc />
    public Task<Result<string>> CalculateAsync(
        SubjectPseudonymRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var recordKey = _recordKeys.Compute(
            request.TenantId,
            CoreSubject.From(request.ChannelType, request.ChannelUserId));

        var pseudonym = recordKey is null
            ? null
            : Compute(
                request.TenantId,
                SubjectPseudonymScope.Of(request.Group, request.ApplicationId),
                recordKey);

        return Task.FromResult(pseudonym is null
            ? Result<string>.Failure(
                MasterKeyMissingCode,
                "The pseudonym cannot be calculated: no master key is set.",
                TransactionErrorCategory.Infrastructure)
            : Result<string>.Success(pseudonym));
    }

    /// <summary>
    /// Computes the pseudonym of a user in a scope.
    /// </summary>
    /// <param name="tenantId">Tenant of the scope; null — none is stated.</param>
    /// <param name="scope">Application or group the pseudonym is for.</param>
    /// <param name="recordKey">Record key of the user, as <see cref="UserRecordKeys"/> computes it.</param>
    /// <returns>The pseudonym; null — no master key is set.</returns>
    public string? Compute(string? tenantId, SubjectPseudonymScope scope, string recordKey)
    {
        ArgumentException.ThrowIfNullOrEmpty(scope.Name);
        ArgumentException.ThrowIfNullOrEmpty(recordKey);

        var input = new KeyedHashInput()
            .Append(TenantKey.Segment(tenantId))
            .Append(scope.IsGroup ? GroupScopeKind : ApplicationScopeKind)
            .Append(scope.Name)
            .Append(recordKey);

        var algorithm = _masterKey.SubjectAlgorithm;
        Span<byte> key = stackalloc byte[HashLength(algorithm)];
        if (!_masterKey.TryDeriveKey(MasterKeyPurposes.SubjectPseudonym, key))
        {
            return null;
        }

        var hash = algorithm switch
        {
            SubjectHashAlgorithm.HmacSha256 => HMACSHA256.HashData(key, input.Bytes),
            SubjectHashAlgorithm.HmacSha384 => HMACSHA384.HashData(key, input.Bytes),
            SubjectHashAlgorithm.HmacSha512 => HMACSHA512.HashData(key, input.Bytes),
            _ => throw UnknownAlgorithm(algorithm)
        };

        return Base64Url.EncodeToString(hash);
    }

    /// <summary>
    /// Whether a value has the form of a pseudonym this calculation gives under the algorithm in force
    /// (SPEC-046 C23): base64url without padding, as long as the output of the algorithm.
    /// </summary>
    /// <param name="value">Value to check.</param>
    /// <returns><see langword="true"/> — the value may be a pseudonym of this calculation.</returns>
    public bool HasPseudonymForm(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        // At the length of the full output, padding or whitespace would decode to fewer bytes than the output.
        var hashLength = HashLength(_masterKey.SubjectAlgorithm);

        return value.Length == Base64Url.GetEncodedLength(hashLength)
            && Base64Url.IsValid(value.AsSpan(), out var decodedLength)
            && decodedLength == hashLength;
    }

    /// <summary>
    /// Length of the output of an algorithm, which is also the length of its key.
    /// </summary>
    /// <param name="algorithm">Algorithm of the calculation.</param>
    /// <returns>Length in bytes.</returns>
    private static int HashLength(SubjectHashAlgorithm algorithm) => algorithm switch
    {
        SubjectHashAlgorithm.HmacSha256 => HMACSHA256.HashSizeInBytes,
        SubjectHashAlgorithm.HmacSha384 => HMACSHA384.HashSizeInBytes,
        SubjectHashAlgorithm.HmacSha512 => HMACSHA512.HashSizeInBytes,
        _ => throw UnknownAlgorithm(algorithm)
    };

    /// <summary>
    /// The exception of an algorithm the calculation does not know.
    /// </summary>
    /// <param name="algorithm">Algorithm of the calculation.</param>
    /// <returns>The exception to throw.</returns>
    private static InvalidOperationException UnknownAlgorithm(SubjectHashAlgorithm algorithm) =>
        new($"The 'sub' algorithm {algorithm} has no calculation.");
}
