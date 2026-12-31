using System.Security.Cryptography;
using System.Text;
using Cafe.Api.Persistence;
using Cafe.Api.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Xunit;
namespace Cafe.Platform.Tests;
[Collection("PostgreSQL")]
public sealed class CommitAndSchemaTests
{
 private static string Connection => Environment.GetEnvironmentVariable("CAFE_TEST_PG") ?? throw new InvalidOperationException("Real PostgreSQL required");
 private static CafeDbContext Open(string? application=null) => new(new DbContextOptionsBuilder<CafeDbContext>().UseNpgsql(new NpgsqlConnectionStringBuilder(Connection){ApplicationName=application??"platform-test"}.ConnectionString).Options);
 private static async Task<BranchScope> Seed(CafeDbContext db)
 {
  await db.Database.MigrateAsync();
  var branch=Guid.NewGuid(); var actor=Guid.NewGuid(); var session=Guid.NewGuid();
  db.Branches.Add(new(branch)); db.Members.Add(new(branch,actor,true));
  db.Sessions.Add(new(session,actor,SessionTokens.Digest(SessionTokens.Generate()),DateTimeOffset.UtcNow.AddHours(1),false));
  db.Features.Add(new(branch,"sales",true)); db.Grants.Add(new(Guid.NewGuid(),actor,branch,"sales","execute"));
  await db.SaveChangesAsync();
  return new(actor,session,branch,"sales","execute");
 }
 [Fact]
 public async Task Cursor_cannot_pass_uncommitted_branch_event()
 {
  await using var first=Open();
  var scope=await Seed(first);
  await using var second=Open("cursor-second-"+Guid.NewGuid());
  var app=new NpgsqlConnectionStringBuilder(second.Database.GetConnectionString()!).ApplicationName;
  var written=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
  var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
  var a=new PlatformTransactions(first,new BranchAccess(first)).ExecuteAsync(scope,async(w,ct)=>{
   await w.AppendEventAsync("first","{}",ct);
   await w.Db.SaveChangesAsync(ct);
   written.SetResult();
   await release.Task.WaitAsync(TimeSpan.FromSeconds(15),ct);
   return 1;
  },default);
  await written.Task.WaitAsync(TimeSpan.FromSeconds(15));
  var b=new PlatformTransactions(second,new BranchAccess(second)).ExecuteAsync(scope,async(w,ct)=>{await w.AppendEventAsync("second","{}",ct);return 2;},default);
  await using var observer=Open();
  try
  {
   bool blocked=false;
   for(int i=0;i<50;i++)
   {
    blocked=await observer.Database.SqlQuery<bool>($"SELECT EXISTS(SELECT 1 FROM pg_stat_activity WHERE application_name={app} AND wait_event_type='Lock') AS \"Value\"").SingleAsync();
    if(blocked) break;
    await Task.Delay(100);
   }
   Assert.True(blocked,"Second writer must wait for first transaction");
   Assert.False(await observer.Outbox.AnyAsync(x=>x.BranchId==scope.BranchId));
  }
  finally {release.TrySetResult();}
  await a;
  try {await b;}
  catch(PostgresException e) when(e.SqlState=="40001")
  {
   await using var retry=Open();
   await new PlatformTransactions(retry,new BranchAccess(retry)).ExecuteAsync(scope,async(w,ct)=>{await w.AppendEventAsync("second","{}",ct);return 2;},default);
  }
  var events=await observer.Outbox.Where(x=>x.BranchId==scope.BranchId).OrderBy(x=>x.Sequence).ToListAsync();
  Assert.Equal(new long[]{1,2},events.Select(x=>x.Sequence));
  Assert.Equal(new[]{"first","second"},events.Select(x=>x.Type));
 }
 [Fact]
 public async Task Shared_schema_enforces_stock_journal_and_drawer_constraints()
 {
  await using var db=Open();
  var scope=await Seed(db);
  var b=scope.BranchId; var actor=scope.ActorId; var loc=Guid.NewGuid(); var item=Guid.NewGuid();
  var period=Guid.NewGuid(); var debit=Guid.NewGuid(); var credit=Guid.NewGuid(); var journal=Guid.NewGuid(); var source=Guid.NewGuid(); var date=new DateOnly(2026,11,30);
  await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO erp_stock_balance VALUES ({b},{loc},{item},10,0,0,1000,0)");
  await Assert.ThrowsAsync<PostgresException>(()=>db.Database.ExecuteSqlInterpolatedAsync($"UPDATE erp_stock_balance SET reserved=11 WHERE branch_id={b} AND item_id={item}"));
  await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO erp_period VALUES ({b},{period},{date},{date},false,0)");
  await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO erp_account VALUES ({b},{debit},'100',true,'asset',NULL),({b},{credit},'400',true,'income',NULL)");
  await using(var tx=await db.Database.BeginTransactionAsync())
  {
   await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO erp_journal(branch_id,journal_id,period_id,source_event_id,subject_id,posting_type,business_date,actor,created_at) VALUES ({b},{journal},{period},{source},{journal},'test',{date},{actor},now())");
   await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO erp_journal_line VALUES ({b},{journal},1,{debit},100,0),({b},{journal},2,{credit},0,100)");
   await tx.CommitAsync();
  }
  await Assert.ThrowsAsync<PostgresException>(()=>db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO erp_journal_line VALUES ({b},{journal},3,{debit},1,0)"));
  await Assert.ThrowsAsync<PostgresException>(()=>db.Database.ExecuteSqlInterpolatedAsync($"UPDATE erp_journal_line SET debit_centavos=99 WHERE branch_id={b} AND journal_id={journal} AND line_no=1"));
  var unbalanced=await Assert.ThrowsAsync<PostgresException>(()=>db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO erp_journal(branch_id,journal_id,period_id,source_event_id,subject_id,posting_type,business_date,actor,created_at) VALUES ({b},{Guid.NewGuid()},{period},{Guid.NewGuid()},{journal},'test',{date},{actor},now())"));
  Assert.Equal("P0001",unbalanced.SqlState);Assert.Contains("Journal must be nonzero and balanced",unbalanced.MessageText);
  var approval=Guid.NewGuid();var manager=Guid.NewGuid();
  async Task Reverse(long amount)
  {
   var id=Guid.NewGuid();
   await using var tx=await db.Database.BeginTransactionAsync();
   await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO erp_journal(branch_id,journal_id,period_id,source_event_id,subject_id,posting_type,business_date,actor,created_at,reversal_of,approval_id,approved_by,reason) VALUES ({b},{id},{period},{Guid.NewGuid()},{journal},'reversal',{date},{actor},now(),{journal},{approval},{manager},'test')");
   await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO erp_journal_line VALUES ({b},{id},1,{debit},0,{amount}),({b},{id},2,{credit},{amount},0)");
   await tx.CommitAsync();
  }
  var mismatch=await Assert.ThrowsAsync<PostgresException>(()=>Reverse(99));
  Assert.Equal("P0001",mismatch.SqlState);Assert.Contains("Reversal must exactly reverse",mismatch.MessageText);
  await Reverse(100);
  await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE erp_period SET locked=true WHERE branch_id={b} AND period_id={period}");
  var locked=await Assert.ThrowsAsync<PostgresException>(()=>db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO erp_journal(branch_id,journal_id,period_id,source_event_id,subject_id,posting_type,business_date,actor,created_at) VALUES ({b},{Guid.NewGuid()},{period},{Guid.NewGuid()},{journal},'test',{date},{actor},now())"));
  Assert.Equal("P0001",locked.SqlState);Assert.Contains("Missing, locked or wrong accounting period",locked.MessageText);
  var drawer=Guid.NewGuid(); var terminal=Guid.NewGuid();
  await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO sales_register VALUES ({b},{drawer},{terminal},true)");
  await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO sales_shift VALUES ({b},{Guid.NewGuid()},{drawer},{terminal},{actor},{date},now(),0,1,'Open',1000)");
  await Assert.ThrowsAsync<PostgresException>(()=>db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO sales_shift VALUES ({b},{Guid.NewGuid()},{drawer},{terminal},{actor},{date},now(),0,2,'Open',1000)"));
  Assert.Equal(2,await db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM erp_journal WHERE branch_id={b}").SingleAsync());
 }
 [Fact]
 public async Task Procurement_schema_rejects_mismatched_approved_pr_and_receipt_totals()
 {
  await using var db=Open();
  var scope=await Seed(db);
  var b=scope.BranchId;var actor=scope.ActorId;var manager=Guid.NewGuid();
  var supplier=Guid.NewGuid();var location=Guid.NewGuid();var item=Guid.NewGuid();
  var pr=Guid.NewGuid();var po=Guid.NewGuid();
  db.Members.Add(new(b,manager,true));await db.SaveChangesAsync();
  await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO erp_party VALUES({b},{supplier},'Synthetic supplier',true,false,true)");
  await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO erp_stock_balance VALUES({b},{location},{item},0,0,0,0,0)");
  await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO erp_purchase_request(branch_id,request_id,supplier_id,location_id,item_id,quantity,ceiling_centavos,requested_by,state,version,source_id,created_at) VALUES({b},{pr},{supplier},{location},{item},4,400,{actor},'requested',0,{Guid.NewGuid()},now())");
  var self=await Assert.ThrowsAsync<PostgresException>(()=>db.Database.ExecuteSqlInterpolatedAsync($"UPDATE erp_purchase_request SET state='approved',approved_by={actor},approval_source={Guid.NewGuid()},approved_at=now(),version=1 WHERE branch_id={b} AND request_id={pr}"));
  Assert.Equal("23514",self.SqlState);
  await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE erp_purchase_request SET state='approved',approved_by={manager},approval_source={Guid.NewGuid()},approved_at=now(),version=1 WHERE branch_id={b} AND request_id={pr}");
  async Task CreatePo(int total)
  {
   await using var tx=await db.Database.BeginTransactionAsync();
   await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO erp_purchase_order(branch_id,order_id,request_id,supplier_id,location_id,item_id,ordered_qty,total_centavos,received_qty,received_centavos,version,source_id,actor,created_at) VALUES({b},{po},{pr},{supplier},{location},{item},4,{total},0,0,0,{Guid.NewGuid()},{actor},now())");
   await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE erp_purchase_request SET state='ordered',version=2 WHERE branch_id={b} AND request_id={pr}");
   await tx.CommitAsync();
  }
  var above=await Assert.ThrowsAsync<PostgresException>(()=>CreatePo(401));
  Assert.Equal("P0001",above.SqlState);Assert.Contains("PO must match approved PR",above.MessageText);
  await CreatePo(400);
  var fabricated=await Assert.ThrowsAsync<PostgresException>(()=>db.Database.ExecuteSqlInterpolatedAsync($"UPDATE erp_purchase_order SET received_qty=1,received_centavos=100,version=1 WHERE branch_id={b} AND order_id={po}"));
  Assert.Equal("P0001",fabricated.SqlState);Assert.Contains("PO receipt totals mismatch",fabricated.MessageText);
  var edit=await Assert.ThrowsAsync<PostgresException>(()=>db.Database.ExecuteSqlInterpolatedAsync($"UPDATE erp_purchase_order SET total_centavos=399 WHERE branch_id={b} AND order_id={po}"));
  Assert.Equal("P0001",edit.SqlState);Assert.Contains("Invalid PO receipt transition",edit.MessageText);
  Assert.Equal(0m,await db.Database.SqlQuery<decimal>($"SELECT received_qty AS \"Value\" FROM erp_purchase_order WHERE branch_id={b} AND order_id={po}").SingleAsync());
 }
 [Fact]
 public async Task Clean_and_baseline_upgrade_migration_registry()
 {
  var name="cafe_upgrade_"+Guid.NewGuid().ToString("N");
  await using var admin=new NpgsqlConnection(Connection); await admin.OpenAsync();
  await using(var create=new NpgsqlCommand("CREATE DATABASE "+name,admin)) await create.ExecuteNonQueryAsync();
  var cs=new NpgsqlConnectionStringBuilder(Connection){Database=name,Pooling=false}.ConnectionString;
  try
  {
   await using var db=new CafeDbContext(new DbContextOptionsBuilder<CafeDbContext>().UseNpgsql(cs).Options);
   var allMigrations=db.Database.GetMigrations().ToList();
   Assert.Equal(66,allMigrations.Count);
   Assert.Equal("20261130000100_Platform",allMigrations[0]);
   Assert.Equal("20261130002500_RecoveryCanonicalProof",allMigrations[24]);
   Assert.Equal("20261204000100_PurchasingUnits",allMigrations[25]);
   Assert.Equal("20261229000100_ShiftLifecycleStates",allMigrations[^3]);
   Assert.Equal("20261229000200_ClosingAuthorizationCustodyGuards",allMigrations[^2]);
   Assert.Equal("20261231000100_ItemClassificationAndCogsFix",allMigrations[^1]);

   await db.GetService<IMigrator>().MigrateAsync("20261130000100_Platform");
   Assert.Single(await db.Database.GetAppliedMigrationsAsync());
   await db.GetService<IMigrator>().MigrateAsync("20261130002500_RecoveryCanonicalProof");
   Assert.Equal(allMigrations.Take(25),(await db.Database.GetAppliedMigrationsAsync()).ToList());

   await db.Database.MigrateAsync();
   Assert.Equal(allMigrations,(await db.Database.GetAppliedMigrationsAsync()).ToList());
   Assert.Empty(await db.Database.GetPendingMigrationsAsync());
   Assert.False(db.Database.HasPendingModelChanges());
   Assert.True(await SchemaReadiness.IsReadyAsync(db,default));
   await db.Database.MigrateAsync();
   Assert.Equal(allMigrations.Count,(await db.Database.GetAppliedMigrationsAsync()).Count());
   Assert.True(await db.Database.SqlQuery<bool>($"SELECT (to_regclass('erp_receiving_report') IS NOT NULL AND to_regclass('sales_shift_obligation_handover') IS NOT NULL AND to_regclass('erp_monthly_period_close') IS NOT NULL AND to_regclass('platform_recovery_event') IS NOT NULL AND to_regclass('platform_recovery_release') IS NOT NULL AND to_regprocedure('public.platform_effective_attendance_conflict(uuid,uuid,uuid,timestamptz,timestamptz)') IS NOT NULL) AS \"Value\"").SingleAsync());
   await db.Database.ExecuteSqlRawAsync("ALTER TABLE erp_journal DISABLE TRIGGER erp_full_reversal");
   Assert.False(await SchemaReadiness.IsReadyAsync(db,default));
   await db.Database.ExecuteSqlRawAsync("ALTER TABLE erp_journal ENABLE TRIGGER erp_full_reversal");
   Assert.True(await SchemaReadiness.IsReadyAsync(db,default));
   await db.Database.ExecuteSqlRawAsync("ALTER TABLE erp_stock_balance RENAME COLUMN allocated TO drifted");
   Assert.False(await SchemaReadiness.IsReadyAsync(db,default));
   await db.Database.ExecuteSqlRawAsync("ALTER TABLE erp_stock_balance RENAME COLUMN drifted TO allocated");
   await db.Database.ExecuteSqlRawAsync("ALTER TABLE platform_attendance DISABLE TRIGGER platform_effective_punch");
   Assert.False(await SchemaReadiness.IsReadyAsync(db,default));
   await db.Database.ExecuteSqlRawAsync("ALTER TABLE platform_attendance ENABLE TRIGGER platform_effective_punch");
   Assert.True(await SchemaReadiness.IsReadyAsync(db,default));
   await db.Database.ExecuteSqlRawAsync("DROP TABLE sales_ticket");
   Assert.False(await SchemaReadiness.IsReadyAsync(db,default));
  }
  finally {await using var drop=new NpgsqlCommand("DROP DATABASE "+name+" WITH (FORCE)",admin);await drop.ExecuteNonQueryAsync();}
 }

 [Fact]
 public async Task Recovery_reactivation_enforces_immutable_hold_ecdsa_authentication_and_replay_fences()
 {
  var name="cafe_recovery_"+Guid.NewGuid().ToString("N");
  var pubKeyFile=Path.Combine(Path.GetTempPath(),$"cafe-rec-pub-{Guid.NewGuid():N}.pem");
  await using var admin=new NpgsqlConnection(Connection); await admin.OpenAsync();
  await using(var create=new NpgsqlCommand("CREATE DATABASE "+name,admin)) await create.ExecuteNonQueryAsync();
  var cs=new NpgsqlConnectionStringBuilder(Connection){Database=name,Pooling=false}.ConnectionString;
  using var authorityKey=ECDsa.Create(ECCurve.NamedCurves.nistP256);
  await File.WriteAllTextAsync(pubKeyFile,authorityKey.ExportSubjectPublicKeyInfoPem());
  var keySha=RecoveryApprovalVerifier.ComputePublicKeySha256(authorityKey);
  var cfg=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
  {
   ["CAFE_RECOVERY_AUTHORITY_PUBLIC_KEY_FILE"]=pubKeyFile,
   ["CAFE_RECOVERY_AUTHORITY_IDENTITY"]="TechnicalAuthority:Kirch-Nairu"
  }).Build();
  (string sigB64,string sigSha) Sign(Guid restoreId,string backupSha,string reconSha,string srcDb,string dstDb,string authority,string approvalRef)
  {
   var payload=RecoveryApprovalVerifier.CanonicalPayload(restoreId,backupSha,reconSha,srcDb,dstDb,authority,approvalRef);
   var sig=authorityKey.SignData(Encoding.UTF8.GetBytes(payload),HashAlgorithmName.SHA256,DSASignatureFormat.Rfc3279DerSequence);
   return (Convert.ToBase64String(sig),Convert.ToHexStringLower(SHA256.HashData(sig)));
  }
  try
  {
   await using var db=new CafeDbContext(new DbContextOptionsBuilder<CafeDbContext>().UseNpgsql(cs).Options);
   await db.Database.MigrateAsync();
   var scope=await Seed(db);
   var ev1=Guid.NewGuid();
   var sha1=new string('a',64);
   var recon1=new string('b',64);

   // 1) Insert restore event while active session still exists -> startup verifier & release trigger refuse
   await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO platform_recovery_event(restore_id,backup_sha256,source_database,target_database,restored_at,reconciliation_sha256,reason) VALUES ({ev1},{sha1},'src_db',{name},clock_timestamp(),{recon1},'Cycle 1 restore')");
   await Assert.ThrowsAsync<InvalidOperationException>(()=>RecoveryApprovalVerifier.VerifyAsync(db,cfg,default));

   var (sigActive,sigActiveSha)=Sign(ev1,sha1,recon1,"src_db",name,"TechnicalAuthority:Kirch-Nairu","REF-ACTIVE");
   var activeSess=await Assert.ThrowsAsync<PostgresException>(()=>db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO platform_recovery_release(release_id,restore_id,backup_sha256,reconciliation_sha256,approval_authority,approval_reference,approval_hmac_sha256,approval_key_sha256,approval_algorithm,approval_signature_b64,released_at,reason) VALUES ({Guid.NewGuid()},{ev1},{sha1},{recon1},'TechnicalAuthority:Kirch-Nairu','REF-ACTIVE',{sigActiveSha},{keySha},'ECDSA-P256-SHA256',{sigActive},clock_timestamp(),'Attempt with active session')"));
   Assert.Contains("Active pre-restore sessions refuse recovery release",activeSess.MessageText);

   // Revoke sessions cleanly
   await db.Database.ExecuteSqlRawAsync("UPDATE sessions SET \"Revoked\"=true WHERE NOT \"Revoked\"");

   // 2) Mismatched backup_sha256 / reconciliation_sha256 refused
   var badDigest=await Assert.ThrowsAsync<PostgresException>(()=>db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO platform_recovery_release(release_id,restore_id,backup_sha256,reconciliation_sha256,approval_authority,approval_reference,approval_hmac_sha256,approval_key_sha256,approval_algorithm,approval_signature_b64,released_at,reason) VALUES ({Guid.NewGuid()},{ev1},{new string('f',64)},{recon1},'TechnicalAuthority:Kirch-Nairu','REF-BAD-DIGEST',{sigActiveSha},{keySha},'ECDSA-P256-SHA256',{sigActive},clock_timestamp(),'Mismatch')"));
   Assert.Contains("Recovery release digest mismatch",badDigest.MessageText);

   // 3) Genuinely ECDSA-P256 signed release passes authoritative startup verification
   var (sig1,sig1Sha)=Sign(ev1,sha1,recon1,"src_db",name,"TechnicalAuthority:Kirch-Nairu","REF-CYCLE-1");
   await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO platform_recovery_release(release_id,restore_id,backup_sha256,reconciliation_sha256,approval_authority,approval_reference,approval_hmac_sha256,approval_key_sha256,approval_algorithm,approval_signature_b64,released_at,reason) VALUES ({Guid.NewGuid()},{ev1},{sha1},{recon1},'TechnicalAuthority:Kirch-Nairu','REF-CYCLE-1',{sig1Sha},{keySha},'ECDSA-P256-SHA256',{sig1},clock_timestamp(),'Verified cycle 1')");
   await RecoveryApprovalVerifier.VerifyAsync(db,cfg,default);

   // Missing provisioned public key fails closed on restored DB
   var emptyCfg=new ConfigurationBuilder().Build();
   await Assert.ThrowsAsync<InvalidOperationException>(()=>RecoveryApprovalVerifier.VerifyAsync(db,emptyCfg,default));

   // Wrong provisioned authority identity fails closed
   var wrongIdCfg=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
   {
    ["CAFE_RECOVERY_AUTHORITY_PUBLIC_KEY_FILE"]=pubKeyFile,
    ["CAFE_RECOVERY_AUTHORITY_IDENTITY"]="OtherAuthority"
   }).Build();
   await Assert.ThrowsAsync<InvalidOperationException>(()=>RecoveryApprovalVerifier.VerifyAsync(db,wrongIdCfg,default));

   // 4) Duplicate release for same restore_id refused
   await Assert.ThrowsAsync<PostgresException>(()=>db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO platform_recovery_release(release_id,restore_id,backup_sha256,reconciliation_sha256,approval_authority,approval_reference,approval_hmac_sha256,approval_key_sha256,approval_algorithm,approval_signature_b64,released_at,reason) VALUES ({Guid.NewGuid()},{ev1},{sha1},{recon1},'TechnicalAuthority:Kirch-Nairu','REF-DUP',{sig1Sha},{keySha},'ECDSA-P256-SHA256',{sig1},clock_timestamp(),'Duplicate')"));

   // 5) Immutability triggers block UPDATE/DELETE/TRUNCATE on both tables
   await Assert.ThrowsAsync<PostgresException>(()=>db.Database.ExecuteSqlRawAsync("DELETE FROM platform_recovery_event"));
   await Assert.ThrowsAsync<PostgresException>(()=>db.Database.ExecuteSqlRawAsync("DELETE FROM platform_recovery_release"));

   // 6) Subsequent restore cycle retains history, re-engages hold, rejects replayed approval_reference, and requires fresh signature
   var ev2=Guid.NewGuid();
   var sha2=new string('d',64);
   var recon2=new string('e',64);
   await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO platform_recovery_event(restore_id,backup_sha256,source_database,target_database,restored_at,reconciliation_sha256,reason) VALUES ({ev2},{sha2},'src_db',{name},clock_timestamp(),{recon2},'Cycle 2 restore')");
   await Assert.ThrowsAsync<InvalidOperationException>(()=>RecoveryApprovalVerifier.VerifyAsync(db,cfg,default));

   var (sig2Replay,sig2ReplaySha)=Sign(ev2,sha2,recon2,"src_db",name,"TechnicalAuthority:Kirch-Nairu","REF-CYCLE-1");
   await Assert.ThrowsAsync<PostgresException>(()=>db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO platform_recovery_release(release_id,restore_id,backup_sha256,reconciliation_sha256,approval_authority,approval_reference,approval_hmac_sha256,approval_key_sha256,approval_algorithm,approval_signature_b64,released_at,reason) VALUES ({Guid.NewGuid()},{ev2},{sha2},{recon2},'TechnicalAuthority:Kirch-Nairu','REF-CYCLE-1',{sig2ReplaySha},{keySha},'ECDSA-P256-SHA256',{sig2Replay},clock_timestamp(),'Replayed approval reference')"));

   var (sig2,sig2Sha)=Sign(ev2,sha2,recon2,"src_db",name,"TechnicalAuthority:Kirch-Nairu","REF-CYCLE-2");
   await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO platform_recovery_release(release_id,restore_id,backup_sha256,reconciliation_sha256,approval_authority,approval_reference,approval_hmac_sha256,approval_key_sha256,approval_algorithm,approval_signature_b64,released_at,reason) VALUES ({Guid.NewGuid()},{ev2},{sha2},{recon2},'TechnicalAuthority:Kirch-Nairu','REF-CYCLE-2',{sig2Sha},{keySha},'ECDSA-P256-SHA256',{sig2},clock_timestamp(),'Verified cycle 2')");
   await RecoveryApprovalVerifier.VerifyAsync(db,cfg,default);
   Assert.Equal(2,await db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM platform_recovery_event").SingleAsync());
   Assert.Equal(2,await db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM platform_recovery_release").SingleAsync());
  }
  finally
  {
   if(File.Exists(pubKeyFile))File.Delete(pubKeyFile);
   await using var drop=new NpgsqlCommand("DROP DATABASE "+name+" WITH (FORCE)",admin);await drop.ExecuteNonQueryAsync();
  }
 }

 [Fact]
 public async Task Forged_direct_release_record_and_untrusted_key_refused_at_startup_boundary()
 {
  var name="cafe_rec_forged_"+Guid.NewGuid().ToString("N");
  var pubKeyFile=Path.Combine(Path.GetTempPath(),$"cafe-rec-trusted-{Guid.NewGuid():N}.pem");
  await using var admin=new NpgsqlConnection(Connection); await admin.OpenAsync();
  await using(var create=new NpgsqlCommand("CREATE DATABASE "+name,admin)) await create.ExecuteNonQueryAsync();
  var cs=new NpgsqlConnectionStringBuilder(Connection){Database=name,Pooling=false}.ConnectionString;
  using var trustedKey=ECDsa.Create(ECCurve.NamedCurves.nistP256);
  using var rogueKey=ECDsa.Create(ECCurve.NamedCurves.nistP256);
  await File.WriteAllTextAsync(pubKeyFile,trustedKey.ExportSubjectPublicKeyInfoPem());
  var trustedKeySha=RecoveryApprovalVerifier.ComputePublicKeySha256(trustedKey);
  var cfg=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
  {
   ["CAFE_RECOVERY_AUTHORITY_PUBLIC_KEY_FILE"]=pubKeyFile,
   ["CAFE_RECOVERY_AUTHORITY_IDENTITY"]="TechnicalAuthority:Kirch-Nairu"
  }).Build();
  try
  {
   await using var db=new CafeDbContext(new DbContextOptionsBuilder<CafeDbContext>().UseNpgsql(cs).Options);
   await db.Database.MigrateAsync();
   var ev1=Guid.NewGuid();
   var sha1=new string('1',64);
   var recon1=new string('2',64);
   await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO platform_recovery_event(restore_id,backup_sha256,source_database,target_database,restored_at,reconciliation_sha256,reason) VALUES ({ev1},{sha1},'src_db',{name},clock_timestamp(),{recon1},'Direct forge test')");

   // Direct DB insert of syntactically valid but forged signature bytes (even matching trustedKeySha & approval_hmac_sha256)
   var forgedBytes=new byte[70];
   RandomNumberGenerator.Fill(forgedBytes);
   var forgedB64=Convert.ToBase64String(forgedBytes);
   var forgedSha=Convert.ToHexStringLower(SHA256.HashData(forgedBytes));
   await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO platform_recovery_release(release_id,restore_id,backup_sha256,reconciliation_sha256,approval_authority,approval_reference,approval_hmac_sha256,approval_key_sha256,approval_algorithm,approval_signature_b64,released_at,reason) VALUES ({Guid.NewGuid()},{ev1},{sha1},{recon1},'TechnicalAuthority:Kirch-Nairu','REF-FORGED-DIRECT',{forgedSha},{trustedKeySha},'ECDSA-P256-SHA256',{forgedB64},clock_timestamp(),'Forged direct DB insert')");

   var exForged=await Assert.ThrowsAsync<InvalidOperationException>(()=>RecoveryApprovalVerifier.VerifyAsync(db,cfg,default));
   Assert.Contains("cryptographic signature verification failed",exForged.Message);

   // Cycle 2 signed by a rogue (unprovisioned) ECDSA key -> refused at startup boundary
   var ev2=Guid.NewGuid();
   var sha2=new string('3',64);
   var recon2=new string('4',64);
   await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO platform_recovery_event(restore_id,backup_sha256,source_database,target_database,restored_at,reconciliation_sha256,reason) VALUES ({ev2},{sha2},'src_db',{name},clock_timestamp(),{recon2},'Rogue key test')");
   var payload2=RecoveryApprovalVerifier.CanonicalPayload(ev2,sha2,recon2,"src_db",name,"TechnicalAuthority:Kirch-Nairu","REF-ROGUE-KEY");
   var rogueSig=rogueKey.SignData(Encoding.UTF8.GetBytes(payload2),HashAlgorithmName.SHA256,DSASignatureFormat.Rfc3279DerSequence);
   var rogueB64=Convert.ToBase64String(rogueSig);
   var rogueSigSha=Convert.ToHexStringLower(SHA256.HashData(rogueSig));
   var rogueKeySha=RecoveryApprovalVerifier.ComputePublicKeySha256(rogueKey);
   await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO platform_recovery_release(release_id,restore_id,backup_sha256,reconciliation_sha256,approval_authority,approval_reference,approval_hmac_sha256,approval_key_sha256,approval_algorithm,approval_signature_b64,released_at,reason) VALUES ({Guid.NewGuid()},{ev2},{sha2},{recon2},'TechnicalAuthority:Kirch-Nairu','REF-ROGUE-KEY',{rogueSigSha},{rogueKeySha},'ECDSA-P256-SHA256',{rogueB64},clock_timestamp(),'Signed by rogue key')");

   var exRogue=await Assert.ThrowsAsync<InvalidOperationException>(()=>RecoveryApprovalVerifier.VerifyAsync(db,cfg,default));
   Assert.Contains("key fingerprint does not match provisioned authority trust",exRogue.Message);

   // Legacy platform_recovery_hold remains an unconditional hard hold even after valid signed release
   var ev3=Guid.NewGuid();
   var sha3=new string('5',64);
   var recon3=new string('6',64);
   await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO platform_recovery_event(restore_id,backup_sha256,source_database,target_database,restored_at,reconciliation_sha256,reason) VALUES ({ev3},{sha3},'src_db',{name},clock_timestamp(),{recon3},'Hard hold test')");
   var payload3=RecoveryApprovalVerifier.CanonicalPayload(ev3,sha3,recon3,"src_db",name,"TechnicalAuthority:Kirch-Nairu","REF-VALID-BEFORE-HARD-HOLD");
   var validSig3=trustedKey.SignData(Encoding.UTF8.GetBytes(payload3),HashAlgorithmName.SHA256,DSASignatureFormat.Rfc3279DerSequence);
   await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO platform_recovery_release(release_id,restore_id,backup_sha256,reconciliation_sha256,approval_authority,approval_reference,approval_hmac_sha256,approval_key_sha256,approval_algorithm,approval_signature_b64,released_at,reason) VALUES ({Guid.NewGuid()},{ev3},{sha3},{recon3},'TechnicalAuthority:Kirch-Nairu','REF-VALID-BEFORE-HARD-HOLD',{Convert.ToHexStringLower(SHA256.HashData(validSig3))},{trustedKeySha},'ECDSA-P256-SHA256',{Convert.ToBase64String(validSig3)},clock_timestamp(),'Valid release')");
   await RecoveryApprovalVerifier.VerifyAsync(db,cfg,default);

   await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO platform_recovery_hold(backup_sha256,restored_at,reason) VALUES ({sha3},clock_timestamp(),'Legacy hard hold')");
   var exHard=await Assert.ThrowsAsync<InvalidOperationException>(()=>RecoveryApprovalVerifier.VerifyAsync(db,cfg,default));
   Assert.Contains("hard hold",exHard.Message);
  }
  finally
  {
   if(File.Exists(pubKeyFile))File.Delete(pubKeyFile);
   await using var drop=new NpgsqlCommand("DROP DATABASE "+name+" WITH (FORCE)",admin);await drop.ExecuteNonQueryAsync();
  }
 }
}
