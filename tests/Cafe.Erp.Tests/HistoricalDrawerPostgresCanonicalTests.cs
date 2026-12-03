#if ERP_PLATFORM
using Cafe.Api.Modules.Erp;
using Npgsql;
using Xunit;

namespace Cafe.Erp.Tests;

public sealed partial class HistoricalDrawerCanonicalTests
{
    // Reference SQL intentionally independent of the C# framing code and any future
    // 02600 functions. This tests actual PostgreSQL bytes, not a SQL string snapshot.
    // Production migration-function parity and persisted proof admission remain separate.
    [Fact]
    public async Task PostgreSqlReferenceFramesMatchAllSevenCanonicalVectors()
    {
        var connection = Environment.GetEnvironmentVariable("CAFE_TEST_PG") ??
            throw new InvalidOperationException("Real PostgreSQL CAFE_TEST_PG required");
        await using var db = new NpgsqlConnection(connection);
        await db.OpenAsync();
        await using (var zone = new NpgsqlCommand("SET TIME ZONE 'Asia/Manila'", db))
            await zone.ExecuteNonQueryAsync();

        var m = await Match(db, "cafe.drawer.mapping.v1", """
            ARRAY[u.ids[1],u.ids[2],u.ids[3],u.ids[4],repeat('A',64),'cash_expense',
            v.day,'rev-7',u.ids[5],u.ids[6],u.ids[6],'AuthenticatedHistoricalRecord',
            'proof:é|"'||chr(10),repeat('B',64),u.ids[7],'authority:v1',u.ids[8],v.instant]
            """, HistoricalDrawerCanonical.Mapping(Historical), 634);
        var plan = new HistoricalPlanFields(U(1), U(9), U(3), U(4), A('A'), A('C'),
            U(10), U(11), U(12), U(13), 7, 12, U(14), A('D'), U(2), m, Day,
            HistoricalDrawerKind.Expense, "Coffee é", 250, HistoricalDrawerDirection.Out,
            U(15), 4, U(5), U(6), U(6), U(16));
        var p = await Match(db, "cafe.drawer.plan.v1", """
            ARRAY[u.ids[1],u.ids[9],u.ids[3],u.ids[4],repeat('A',64),repeat('C',64),
            u.ids[10],u.ids[11],u.ids[12],u.ids[13],7::bigint::text,12::bigint::text,
            u.ids[14],repeat('D',64),u.ids[2],@prior,v.day,'Expense','Coffee é','PHP',
            250::bigint::text,'Out',u.ids[15],4::bigint::text,u.ids[5],u.ids[6],u.ids[6],u.ids[16]]
            """, HistoricalDrawerCanonical.Plan(plan), 931, m);
        await Match(db, "cafe.drawer.command.v1", """
            ARRAY[u.ids[1],u.ids[9],u.ids[3],u.ids[14],u.ids[17],u.ids[16],@prior]
            """, HistoricalDrawerCanonical.Command(new(U(1),U(9),U(3),U(14),U(17),U(16),p)), 324, p);
        var s = await Match(db, "cafe.drawer.attestation.v1", """
            ARRAY[u.ids[1],u.ids[2],u.ids[3],u.ids[4],repeat('A',64),repeat('C',64),
            u.ids[10],u.ids[11],u.ids[12],u.ids[13],u.ids[18],u.ids[8],u.ids[19],
            7::bigint::text,11::bigint::text,12::bigint::text,v.day,'Expense',250::bigint::text,
            'Coffee é','cash_expense',u.ids[5],u.ids[6],u.ids[6],u.ids[2],
            'cafe.central.drawer-mapping.v1',v.instant]
            """, HistoricalDrawerCanonical.Attestation(Attestation), 873);
        var snapshot = Historical with
        {
            EffectiveRevision = U(2).ToString("D"),
            ProofKind = HistoricalMappingProofKind.ContemporaneousSnapshot,
            ProofReference = "intent:" + U(3).ToString("D"),
            ProofContentSha256 = s,
            ProvenanceActor = U(13),
            AuthorityReference = HistoricalDrawerCanonical.IssuerCode,
            VerifiedBy = null
        };
        await Match(db, "cafe.drawer.mapping.v1", """
            ARRAY[u.ids[1],u.ids[2],u.ids[3],u.ids[4],repeat('A',64),'cash_expense',v.day,
            u.ids[2],u.ids[5],u.ids[6],u.ids[6],'ContemporaneousSnapshot','intent:'||u.ids[3],
            @prior,u.ids[13],'cafe.central.drawer-mapping.v1',NULL::text,v.instant]
            """, HistoricalDrawerCanonical.Mapping(snapshot), 674, s);
        await Match(db, "cafe.drawer.vector.v1", """
            ARRAY[NULL::text,'','é','e'||chr(769),'a:b'||chr(10)||'"',
            (-1)::bigint::text,9223372036854775807::bigint::text,v.instant]
            """, HistoricalDrawerCanonical.DiagnosticVector(null,"","é","e\u0301","a:b\n\"",-1,long.MaxValue,T), 99);
        await Match(db, "cafe.drawer.vector.v1", """
            ARRAY['',NULL::text,'é','e'||chr(769),'a:b'||chr(10)||'"',
            (-1)::bigint::text,9223372036854775807::bigint::text,v.instant]
            """, HistoricalDrawerCanonical.DiagnosticVector("",null,"é","e\u0301","a:b\n\"",-1,long.MaxValue,T), 99);
    }

    private static async Task<string> Match(NpgsqlConnection db,string domain,string fields,
        byte[] csharp,int length,string? prior=null)
    {
        // fields is a compile-time test fixture SQL expression, never runtime request data.
        var sql = """
            WITH u AS (
                SELECT array_agg(('00000000-0000-4000-8000-'||lpad(i::text,12,'0'))::uuid::text ORDER BY i) AS ids
                FROM generate_series(1,19) AS g(i)
            ), v AS (
                SELECT to_char(DATE '2026-11-30','YYYY-MM-DD') AS day,
                    to_char(TIMESTAMPTZ '2026-11-30 16:00:00.123456+08' AT TIME ZONE 'UTC',
                    'YYYY-MM-DD"T"HH24:MI:SS.US"Z"') AS instant
            ), f AS (SELECT
            """ + " " + fields + """
             AS fields FROM u CROSS JOIN v),
            b AS (
                SELECT convert_to(@domain||chr(10),'UTF8') ||
                    COALESCE((SELECT string_agg(
                        CASE WHEN val IS NULL THEN convert_to('-1:','UTF8')
                        ELSE convert_to(octet_length(convert_to(val,'UTF8'))::text||':','UTF8')
                            ||convert_to(val,'UTF8') END,
                        ''::bytea ORDER BY ord)
                    FROM unnest(f.fields) WITH ORDINALITY AS x(val,ord)),''::bytea) AS bytes
                FROM f
            )
            SELECT bytes,upper(encode(sha256(bytes),'hex')) FROM b
            """;
        await using var cmd = new NpgsqlCommand(sql,db);
        cmd.Parameters.AddWithValue("domain",domain);
        if (prior is not null) cmd.Parameters.AddWithValue("prior",prior);
        await using var result = await cmd.ExecuteReaderAsync();
        Assert.True(await result.ReadAsync());
        var pg = result.GetFieldValue<byte[]>(0);
        var digest = result.GetString(1);
        Assert.Equal(length,pg.Length);
        Assert.Equal(csharp,pg);
        Assert.Equal(HistoricalDrawerCanonical.Digest(csharp),digest);
        Assert.False(await result.ReadAsync());
        return digest;
    }
}
#endif
