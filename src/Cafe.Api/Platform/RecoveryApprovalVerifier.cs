using System.Security.Cryptography;
using System.Text;
using Cafe.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace Cafe.Api.Platform;

public static class RecoveryApprovalVerifier
{
 public const string PayloadPrefix = "cafe-recovery-release-v1";
 public const string AlgorithmName = "ECDSA-P256-SHA256";

 public sealed record RecoveryReleaseRow(
  Guid RestoreId,
  string EventBackupSha256,
  string SourceDatabase,
  string TargetDatabase,
  DateTimeOffset RestoredAt,
  string EventReconciliationSha256,
  Guid? ReleaseId,
  string? ReleaseBackupSha256,
  string? ReleaseReconciliationSha256,
  string? ApprovalAuthority,
  string? ApprovalReference,
  string? ApprovalHmacSha256,
  string? ApprovalKeySha256,
  string? ApprovalAlgorithm,
  string? ApprovalSignatureB64,
  DateTimeOffset? ReleasedAt,
  string CurrentDatabase);

 public static string CanonicalPayload(
  Guid restoreId,
  string backupSha256,
  string reconciliationSha256,
  string sourceDatabase,
  string targetDatabase,
  string approvalAuthority,
  string approvalReference) =>
  $"{PayloadPrefix}|{restoreId:D}|{backupSha256}|{reconciliationSha256}|{sourceDatabase}|{targetDatabase}|{approvalAuthority}|{approvalReference}";

 public static string ComputePublicKeySha256(ECDsa publicKey) =>
  Convert.ToHexStringLower(SHA256.HashData(publicKey.ExportSubjectPublicKeyInfo()));

 public static async Task VerifyAsync(CafeDbContext db, IConfiguration cfg, CancellationToken ct)
 {
  var hasHardHold = await db.Database.SqlQuery<bool>(
   $"SELECT EXISTS(SELECT 1 FROM platform_recovery_hold) AS \"Value\"").SingleAsync(ct);
  if (hasHardHold)
   throw new InvalidOperationException("Recovery hard hold refused startup.");

  var rows = await db.Database.SqlQuery<RecoveryReleaseRow>($"""
   SELECT e.restore_id AS "RestoreId",
          e.backup_sha256 AS "EventBackupSha256",
          e.source_database AS "SourceDatabase",
          e.target_database AS "TargetDatabase",
          e.restored_at AS "RestoredAt",
          e.reconciliation_sha256 AS "EventReconciliationSha256",
          r.release_id AS "ReleaseId",
          r.backup_sha256 AS "ReleaseBackupSha256",
          r.reconciliation_sha256 AS "ReleaseReconciliationSha256",
          r.approval_authority AS "ApprovalAuthority",
          r.approval_reference AS "ApprovalReference",
          r.approval_hmac_sha256 AS "ApprovalHmacSha256",
          r.approval_key_sha256 AS "ApprovalKeySha256",
          r.approval_algorithm AS "ApprovalAlgorithm",
          r.approval_signature_b64 AS "ApprovalSignatureB64",
          r.released_at AS "ReleasedAt",
          current_database()::text AS "CurrentDatabase"
   FROM platform_recovery_event e
   LEFT JOIN platform_recovery_release r ON r.restore_id = e.restore_id
   ORDER BY e.restored_at DESC, e.restore_id DESC
   """).ToListAsync(ct);

  if (rows.Count == 0)
   return;

  foreach (var row in rows)
  {
   if (row.ReleaseId is null
       || !string.Equals(row.ReleaseBackupSha256, row.EventBackupSha256, StringComparison.Ordinal)
       || !string.Equals(row.ReleaseReconciliationSha256, row.EventReconciliationSha256, StringComparison.Ordinal)
       || row.ReleasedAt is null
       || row.ReleasedAt.Value < row.RestoredAt)
   {
    throw new InvalidOperationException("Unreleased or mismatched recovery event refused startup.");
   }
  }

  var keyPath = cfg["CAFE_RECOVERY_AUTHORITY_PUBLIC_KEY_FILE"];
  if (string.IsNullOrWhiteSpace(keyPath) || !Path.IsPathFullyQualified(keyPath) || !File.Exists(keyPath))
   throw new InvalidOperationException("Provisioned external recovery authority public key file is required to authorize restored database startup.");

  var pem = await File.ReadAllTextAsync(keyPath, ct);
  using var ecdsa = ECDsa.Create();
  try
  {
   ecdsa.ImportFromPem(pem);
  }
  catch (Exception ex)
  {
   throw new InvalidOperationException("Provisioned recovery authority public key is invalid.", ex);
  }
  if (ecdsa.KeySize != 256)
   throw new InvalidOperationException("Provisioned recovery authority public key must be ECDSA P-256.");

  var expectedKeySha = ComputePublicKeySha256(ecdsa);
  var expectedAuthority = cfg["CAFE_RECOVERY_AUTHORITY_IDENTITY"];

  var latest = rows[0];
  if (!string.Equals(latest.TargetDatabase, latest.CurrentDatabase, StringComparison.Ordinal))
   throw new InvalidOperationException("Recovery event target database does not match current database.");
  if (!string.Equals(latest.ApprovalAlgorithm, AlgorithmName, StringComparison.Ordinal))
   throw new InvalidOperationException("Unsupported recovery approval signature algorithm.");
  if (!string.Equals(latest.ApprovalKeySha256, expectedKeySha, StringComparison.Ordinal))
   throw new InvalidOperationException("Recovery release key fingerprint does not match provisioned authority trust.");
  if (!string.IsNullOrWhiteSpace(expectedAuthority)
      && !string.Equals(latest.ApprovalAuthority, expectedAuthority.Trim(), StringComparison.Ordinal))
   throw new InvalidOperationException("Recovery release authority identity does not match provisioned trust.");
  if (string.IsNullOrWhiteSpace(latest.ApprovalSignatureB64) || string.IsNullOrWhiteSpace(latest.ApprovalHmacSha256))
   throw new InvalidOperationException("Recovery release signature missing.");

  byte[] sigBytes;
  try
  {
   sigBytes = Convert.FromBase64String(latest.ApprovalSignatureB64.Trim());
  }
  catch (FormatException ex)
  {
   throw new InvalidOperationException("Recovery release signature is not valid base64.", ex);
  }

  var sigDigest = Convert.ToHexStringLower(SHA256.HashData(sigBytes));
  if (!string.Equals(sigDigest, latest.ApprovalHmacSha256, StringComparison.Ordinal))
   throw new InvalidOperationException("Recovery release signature digest mismatch.");

  var payload = CanonicalPayload(
   latest.RestoreId,
   latest.EventBackupSha256,
   latest.EventReconciliationSha256,
   latest.SourceDatabase,
   latest.TargetDatabase,
   latest.ApprovalAuthority ?? string.Empty,
   latest.ApprovalReference ?? string.Empty);

  if (!ecdsa.VerifyData(Encoding.UTF8.GetBytes(payload), sigBytes, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence))
   throw new InvalidOperationException("Recovery release cryptographic signature verification failed.");

  var unbalanced = await db.Database.SqlQuery<bool>($"""
   SELECT EXISTS(
    SELECT 1 FROM erp_journal_line
    GROUP BY branch_id, journal_id
    HAVING sum(debit_centavos) <> sum(credit_centavos)
   ) AS "Value"
   """).SingleAsync(ct);
  if (unbalanced)
   throw new InvalidOperationException("Unbalanced financial journals refuse restored database startup.");
 }
}
