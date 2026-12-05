using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Cafe.Api.Platform;

namespace Cafe.Api.Modules.Erp;

// Original #38: Onboarding CSV import with dry-run validation, duplicate detection/resolution & idempotent commit
public sealed record OnboardingImportDryRun(string EntityKind, string CsvText);
public sealed record OnboardingImportCommit(Guid SourceId, Guid BatchId, string EntityKind, string CsvText, string DuplicateStrategy, string Reason);
public sealed record OnboardingImportPreviewRow(int RowNumber, string Key, string Status, string Message, Guid? ExistingId, IReadOnlyDictionary<string, string> Fields);
public sealed record OnboardingImportPreview(
    string EntityKind, string BatchHash, int TotalRows, int NewRows, int DuplicateRows, int ErrorRows,
    IReadOnlyList<OnboardingImportPreviewRow> Rows);
public sealed record OnboardingImportCommitResult(
    Guid BatchId, string EntityKind, string DuplicateStrategy, string BatchHash,
    int InsertedCount, int UpdatedCount, int SkippedCount);

public sealed partial class PostgresErpTransactions
{
    private static void OnboardingImportEnabled()
    {
#if !(CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS)
        throw new InvalidOperationException("Onboarding CSV import requires development/qualification profile");
#endif
    }

    private static List<string[]> ParseRfc4180Csv(string csv)
    {
        if (string.IsNullOrWhiteSpace(csv)) throw new ArgumentException("CSV content is required");
        if (csv.Length > 512 * 1024) throw new ArgumentException("CSV content exceeds 512 KB safety limit");
        var rows = new List<string[]>();
        var currentRow = new List<string>();
        var field = new StringBuilder();
        bool inQuotes = false;
        for (int i = 0; i < csv.Length; i++)
        {
            char ch = csv[i];
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < csv.Length && csv[i + 1] == '"') { field.Append('"'); i++; }
                    else inQuotes = false;
                }
                else field.Append(ch);
            }
            else
            {
                if (ch == '"' && field.Length == 0) inQuotes = true;
                else if (ch == ',') { currentRow.Add(field.ToString().Trim()); field.Clear(); }
                else if (ch == '\r' || ch == '\n')
                {
                    if (ch == '\r' && i + 1 < csv.Length && csv[i + 1] == '\n') i++;
                    currentRow.Add(field.ToString().Trim()); field.Clear();
                    if (currentRow.Any(x => x.Length > 0)) rows.Add(currentRow.ToArray());
                    currentRow.Clear();
                }
                else field.Append(ch);
            }
        }
        if (inQuotes) throw new ArgumentException("Unterminated quoted field in CSV");
        currentRow.Add(field.ToString().Trim());
        if (currentRow.Any(x => x.Length > 0)) rows.Add(currentRow.ToArray());
        if (rows.Count < 2) throw new ArgumentException("CSV must include a header row and at least one data row");
        if (rows.Count - 1 > 500) throw new ArgumentException("Maximum 500 data rows per onboarding import batch");
        return rows;
    }

    private static string ComputeCsvHash(string entityKind, string csv) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{entityKind}\n{csv.Replace("\r\n", "\n").Trim()}"))).ToLowerInvariant();

    private static async Task<OnboardingImportPreview> AnalyzeCsvAsync(Sql s, string entityKind, string csv)
    {
        if (entityKind is not ("Locations" or "Items" or "Parties"))
            throw new ArgumentException("EntityKind must be Locations, Items, or Parties");

        var parsed = ParseRfc4180Csv(csv);
        var headers = parsed[0].Select(h => h.Trim().ToLowerInvariant()).ToArray();
        int Col(string name) => Array.IndexOf(headers, name);

        var existingByKey = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        if (entityKind == "Locations")
        {
            var existing = await s.Read("SELECT location_id, name FROM erp_location WHERE branch_id=@branch",
                r => (Id: r.GetGuid(0), Name: r.GetString(1)));
            foreach (var x in existing) existingByKey[x.Name.Trim()] = x.Id;
        }
        else if (entityKind == "Items")
        {
            var existing = await s.Read("SELECT item_id, name FROM erp_item WHERE branch_id=@branch",
                r => (Id: r.GetGuid(0), Name: r.GetString(1)));
            foreach (var x in existing) existingByKey[x.Name.Trim()] = x.Id;
        }
        else
        {
            var existing = await s.Read("SELECT party_id, name FROM erp_party WHERE branch_id=@branch",
                r => (Id: r.GetGuid(0), Name: r.GetString(1)));
            foreach (var x in existing) existingByKey[x.Name.Trim()] = x.Id;
        }

        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var previewRows = new List<OnboardingImportPreviewRow>(parsed.Count - 1);
        int newCount = 0, dupCount = 0, errCount = 0;

        for (int i = 1; i < parsed.Count; i++)
        {
            var cols = parsed[i];
            string Get(string h) { int idx = Col(h); return idx >= 0 && idx < cols.Length ? cols[idx].Trim() : ""; }
            var fields = new Dictionary<string, string>(StringComparer.Ordinal);
            string key = "";
            string? err = null;

            if (entityKind == "Locations")
            {
                var name = Get("name");
                var activeRaw = Get("active");
                var active = string.IsNullOrEmpty(activeRaw) ? "true" : activeRaw.ToLowerInvariant();
                fields["name"] = name; fields["active"] = active;
                key = name;
                if (name.Length is < 1 or > 100) err = "Location name (1-100 chars) required";
                else if (active is not ("true" or "false")) err = "Active must be true or false";
            }
            else if (entityKind == "Items")
            {
                var name = Get("name");
                var unit = Get("base_unit").ToLowerInvariant();
                var activeRaw = Get("active");
                var active = string.IsNullOrEmpty(activeRaw) ? "true" : activeRaw.ToLowerInvariant();
                fields["name"] = name; fields["base_unit"] = unit; fields["active"] = active;
                key = name;
                if (name.Length is < 1 or > 100) err = "Item name (1-100 chars) required";
                else if (unit is not ("g" or "ml" or "each")) err = "base_unit must be g, ml, or each";
                else if (active is not ("true" or "false")) err = "Active must be true or false";
            }
            else
            {
                var name = Get("name");
                var supplierRaw = Get("supplier").ToLowerInvariant();
                var customerRaw = Get("customer").ToLowerInvariant();
                var activeRaw = Get("active");
                var supplier = string.IsNullOrEmpty(supplierRaw) ? "false" : supplierRaw;
                var customer = string.IsNullOrEmpty(customerRaw) ? "false" : customerRaw;
                var active = string.IsNullOrEmpty(activeRaw) ? "true" : activeRaw.ToLowerInvariant();
                fields["name"] = name; fields["supplier"] = supplier; fields["customer"] = customer; fields["active"] = active;
                key = name;
                if (name.Length is < 1 or > 100) err = "Party name (1-100 chars) required";
                else if (supplier is not ("true" or "false") || customer is not ("true" or "false")) err = "supplier/customer must be true or false";
                else if (supplier == "false" && customer == "false") err = "Party must be supplier or customer";
                else if (active is not ("true" or "false")) err = "Active must be true or false";
            }

            if (err is not null)
            {
                errCount++;
                previewRows.Add(new(i + 1, key, "Error", err, null, fields));
            }
            else if (!seenKeys.Add(key))
            {
                dupCount++;
                previewRows.Add(new(i + 1, key, "DuplicateInFile", $"Duplicate key '{key}' within CSV file", null, fields));
            }
            else if (existingByKey.TryGetValue(key, out var existingId))
            {
                dupCount++;
                previewRows.Add(new(i + 1, key, "DuplicateExisting", $"Matches existing branch record {existingId:D}", existingId, fields));
            }
            else
            {
                newCount++;
                previewRows.Add(new(i + 1, key, "New", "Ready to import", null, fields));
            }
        }

        return new OnboardingImportPreview(entityKind, ComputeCsvHash(entityKind, csv), previewRows.Count, newCount, dupCount, errCount, previewRows);
    }

    public async Task<OnboardingImportPreview> OnboardingImportDryRunAsync(PlatformWork w, OnboardingImportDryRun c, CancellationToken ct)
    {
        OnboardingImportEnabled();
        var ok = w.Scope.Feature == "erp" && w.Scope.Action is "stock_read" or "stock_setup" or "party_write";
        if (!ok) throw new UnauthorizedAccessException();
        return await AnalyzeCsvAsync(new Sql(w, ct), c.EntityKind, c.CsvText);
    }

    public Task<ErpResult> OnboardingImportCommitAsync(PlatformWork w, OnboardingImportCommit c, CancellationToken ct)
    {
        OnboardingImportEnabled();
        if (c.EntityKind == "Parties") Scope(w, "party_write");
        else Scope(w, "stock_setup");
        Required(c.BatchId);
        if (c.SourceId != c.BatchId) throw new ArgumentException("Source-bound import batch identity required");
        if (c.DuplicateStrategy is not ("Skip" or "Update" or "Reject"))
            throw new ArgumentException("DuplicateStrategy must be Skip, Update, or Reject");
        var reason = FinanceReason(c.Reason);
        c = c with { Reason = reason };

        return Execute(w, "proc_onboarding_csv_import", c.SourceId, c, async s =>
        {
            var preview = await AnalyzeCsvAsync(s, c.EntityKind, c.CsvText);
            if (preview.ErrorRows > 0)
                throw new InvalidOperationException($"Cannot commit CSV import: {preview.ErrorRows} row(s) failed validation");
            if (preview.Rows.Any(r => r.Status == "DuplicateInFile"))
                throw new InvalidOperationException("Cannot commit CSV import containing duplicate keys within the same file");
            if (c.DuplicateStrategy == "Reject" && preview.DuplicateRows > 0)
                throw new InvalidOperationException($"Duplicate strategy Reject blocked commit: {preview.DuplicateRows} existing duplicate(s) detected");

            int inserted = 0, updated = 0, skipped = 0;
            foreach (var row in preview.Rows)
            {
                if (row.Status == "DuplicateExisting")
                {
                    if (c.DuplicateStrategy == "Skip") { skipped++; continue; }
                    var eid = row.ExistingId!.Value;
                    if (c.EntityKind == "Locations")
                    {
                        await s.Changed("UPDATE erp_location SET active=@active, version=version+1 WHERE branch_id=@branch AND location_id=@id",
                            ("id", eid), ("active", row.Fields["active"] == "true"));
                    }
                    else if (c.EntityKind == "Items")
                    {
                        // Preserve base_unit immutability: only update active flag if base_unit matches
                        await s.Changed("UPDATE erp_item SET active=@active, version=version+1 WHERE branch_id=@branch AND item_id=@id AND base_unit=@unit",
                            ("id", eid), ("active", row.Fields["active"] == "true"), ("unit", row.Fields["base_unit"]));
                    }
                    else
                    {
                        // Never remove existing supplier/customer roles
                        await s.Changed("UPDATE erp_party SET supplier=(supplier OR @sup), customer=(customer OR @cust), active=@active WHERE branch_id=@branch AND party_id=@id",
                            ("id", eid), ("sup", row.Fields["supplier"] == "true"), ("cust", row.Fields["customer"] == "true"), ("active", row.Fields["active"] == "true"));
                    }
                    updated++;
                }
                else
                {
                    var newId = DeterministicGuid(s.Branch, $"csv-import:{c.EntityKind}:{row.Key.ToLowerInvariant()}", c.BatchId);
                    if (c.EntityKind == "Locations")
                        await s.Changed("INSERT INTO erp_location(branch_id,location_id,name,active,version) VALUES(@branch,@id,@name,@active,0)",
                            ("id", newId), ("name", row.Fields["name"]), ("active", row.Fields["active"] == "true"));
                    else if (c.EntityKind == "Items")
                        await s.Changed("INSERT INTO erp_item(branch_id,item_id,name,base_unit,active,version) VALUES(@branch,@id,@name,@unit,@active,0)",
                            ("id", newId), ("name", row.Fields["name"]), ("unit", row.Fields["base_unit"]), ("active", row.Fields["active"] == "true"));
                    else
                        await s.Changed("INSERT INTO erp_party(branch_id,party_id,name,supplier,customer,active) VALUES(@branch,@id,@name,@sup,@cust,@active)",
                            ("id", newId), ("name", row.Fields["name"]), ("sup", row.Fields["supplier"] == "true"), ("cust", row.Fields["customer"] == "true"), ("active", row.Fields["active"] == "true"));
                    inserted++;
                }
            }

            w.AppendAudit("erp.onboarding-csv-import", c.BatchId.ToString("D"),
                $"CSV import {c.EntityKind} ({c.DuplicateStrategy}): +{inserted} ~{updated} ={skipped} [{preview.BatchHash[..12]}]", c.SourceId.ToString("D"));
            return Document();
        }, ct);
    }
}
