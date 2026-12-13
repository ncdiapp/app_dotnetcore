using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Linq;

namespace App.BL
{
    public class KeyRotationResult
    {
        public bool Success;
        public string ErrorMessage;
        public int ValuesFound, ValuesRotated, ValuesAlreadyRotated;
        public List<string> Steps = new List<string>();
    }

    /// <summary>
    /// Re-encrypts every "AES:" / "AES2:" value in the master database and in every database registered in
    /// AppDataSourceRegister, from the old key to the new key (written as AES2). It scans all text columns instead of
    /// a fixed table list, so a column added later cannot be missed and left unreadable.
    /// Safe to repeat: a value that no longer opens with the old key but opens with the new key counts as done.
    /// All values are checked first (nothing is changed unless every value opens), then each database is updated
    /// in one transaction.
    /// </summary>
    public static class EncryptionKeyRotationBL
    {
        private class Column { public string Schema, Table, Name, PkName; }
        private class Hit { public Column Col; public object Pk; public string Old, New; public bool Done; }

        public static KeyRotationResult Rotate(string masterConnectionString, string oldKey, string newKey, bool dryRun)
        {
            var result = new KeyRotationResult();
            try
            {
                if (string.IsNullOrWhiteSpace(oldKey) || string.IsNullOrWhiteSpace(newKey))
                    return Fail(result, "Both the old and the new key are required.");
                if (oldKey == newKey)
                    return Fail(result, "The new key must differ from the old key.");

                var databases = ListDatabases(masterConnectionString, oldKey, newKey);
                result.Steps.Add($"Databases to scan: {databases.Count}");

                var plan = new List<(string conn, List<Hit> hits)>();
                foreach (var conn in databases)
                {
                    var hits = Scan(conn, oldKey, newKey, out string problem);
                    if (problem != null) return Fail(result, problem);
                    plan.Add((conn, hits));
                    result.Steps.Add($"{new SqlConnectionStringBuilder(conn).InitialCatalog}: {hits.Count} encrypted value(s), {hits.Count(h => h.Done)} already on the new key");
                }

                result.ValuesFound = plan.Sum(p => p.hits.Count);
                result.ValuesAlreadyRotated = plan.Sum(p => p.hits.Count(h => h.Done));
                if (dryRun)
                {
                    result.Steps.Add("Dry run: every value can be read; nothing was changed.");
                    result.Success = true;
                    return result;
                }

                foreach (var (conn, hits) in plan)
                    result.ValuesRotated += Apply(conn, hits);
                result.Steps.Add($"Re-encrypted {result.ValuesRotated} value(s).");

                // Prove the result: every value must now open with the new key alone.
                foreach (var conn in databases)
                {
                    var check = Scan(conn, newKey, newKey + "\0unused", out string problem);
                    if (problem != null) return Fail(result, "Verification failed: " + problem);
                }
                result.Steps.Add("Verified: all values open with the new key.");
                result.Success = true;
            }
            catch (Exception ex)
            {
                NLog.LogManager.GetCurrentClassLogger().Error(ex, nameof(Rotate));
                result.ErrorMessage = ex.Message;
            }
            return result;
        }

        private static KeyRotationResult Fail(KeyRotationResult r, string message) { r.ErrorMessage = message; return r; }

        // Master database first, then each registered database (deduplicated by server + catalog).
        private static List<string> ListDatabases(string masterConn, string oldKey, string newKey)
        {
            var list = new List<string> { masterConn };
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Key(masterConn) };
            using (var cn = new SqlConnection(masterConn))
            {
                cn.Open();
                using (var cmd = new SqlCommand("SELECT ConnectionString FROM dbo.AppDataSourceRegister WHERE ConnectionString IS NOT NULL", cn))
                using (var rd = cmd.ExecuteReader())
                    while (rd.Read())
                    {
                        string stored = rd.GetString(0);
                        string plain = OpenWithEither(stored, oldKey, newKey, out _);
                        if (string.IsNullOrWhiteSpace(plain)) continue;
                        if (seen.Add(Key(plain))) list.Add(plain);
                    }
            }
            return list;
        }

        private static string Key(string conn)
        {
            var b = new SqlConnectionStringBuilder(conn);
            return b.DataSource + "|" + b.InitialCatalog;
        }

        // Old key first, then the new key (a value already rotated by an earlier, interrupted run).
        private static string OpenWithEither(string stored, string oldKey, string newKey, out bool alreadyNew)
        {
            alreadyNew = false;
            if (!AppConnectionStringEncryptionBL.IsEncrypted(stored)) return stored;
            try { return AppConnectionStringEncryptionBL.Decrypt(stored, oldKey); }
            catch (Exception oldEx) when (oldEx is System.Security.Cryptography.CryptographicException || oldEx is FormatException)
            {
                // fall through and try the new key
            }
            alreadyNew = true;
            return AppConnectionStringEncryptionBL.Decrypt(stored, newKey);
        }

        private static List<Hit> Scan(string conn, string oldKey, string newKey, out string problem)
        {
            problem = null;
            var hits = new List<Hit>();
            string db = new SqlConnectionStringBuilder(conn).InitialCatalog;
            using (var cn = new SqlConnection(conn))
            {
                cn.Open();
                foreach (var col in TextColumns(cn))
                {
                    if (col.PkName == null)
                    {
                        if (HasEncrypted(cn, col))
                        {
                            problem = $"{db}.{col.Schema}.{col.Table}.{col.Name} holds encrypted values but the table has no single-column primary key; rotation cannot update it safely. No data was changed.";
                            return hits;
                        }
                        continue;
                    }
                    string sql = $"SELECT {Q(col.PkName)}, {Q(col.Name)} FROM {Q(col.Schema)}.{Q(col.Table)} WHERE {Q(col.Name)} LIKE 'AES:%' OR {Q(col.Name)} LIKE 'AES2:%'";
                    using (var cmd = new SqlCommand(sql, cn) { CommandTimeout = 600 })
                    using (var rd = cmd.ExecuteReader())
                        while (rd.Read())
                        {
                            string stored = rd.IsDBNull(1) ? null : rd.GetString(1);
                            if (!AppConnectionStringEncryptionBL.IsEncrypted(stored)) continue; // LIKE is case-insensitive
                            string plain;
                            bool done;
                            try { plain = OpenWithEither(stored, oldKey, newKey, out done); }
                            catch (Exception ex)
                            {
                                problem = $"{db}.{col.Schema}.{col.Table}.{col.Name} (key {rd.GetValue(0)}) does not open with the old or the new key ({ex.GetType().Name}). No data was changed.";
                                return hits;
                            }
                            hits.Add(new Hit
                            {
                                Col = col, Pk = rd.GetValue(0), Old = stored, Done = done,
                                New = done ? stored : AppConnectionStringEncryptionBL.Encrypt(plain, newKey, 2)
                            });
                        }
                }
            }
            return hits;
        }

        private static int Apply(string conn, List<Hit> hits)
        {
            int n = 0;
            var todo = hits.Where(h => !h.Done).ToList();
            if (todo.Count == 0) return 0;
            using (var cn = new SqlConnection(conn))
            {
                cn.Open();
                using (var tx = cn.BeginTransaction())
                {
                    foreach (var h in todo)
                    {
                        string sql = $"UPDATE {Q(h.Col.Schema)}.{Q(h.Col.Table)} SET {Q(h.Col.Name)} = @new WHERE {Q(h.Col.PkName)} = @pk AND {Q(h.Col.Name)} = @old";
                        using (var cmd = new SqlCommand(sql, cn, tx))
                        {
                            cmd.Parameters.AddWithValue("@new", h.New);
                            cmd.Parameters.AddWithValue("@pk", h.Pk);
                            cmd.Parameters.AddWithValue("@old", h.Old);
                            int rows = cmd.ExecuteNonQuery();
                            if (rows != 1) throw new InvalidOperationException(
                                $"{h.Col.Table}.{h.Col.Name} (key {h.Pk}) changed while rotating; stop the application and run again.");
                            n++;
                        }
                    }
                    tx.Commit();
                }
            }
            return n;
        }

        private static bool HasEncrypted(SqlConnection cn, Column c)
        {
            string sql = $"SELECT TOP 1 1 FROM {Q(c.Schema)}.{Q(c.Table)} WHERE {Q(c.Name)} LIKE 'AES:%' OR {Q(c.Name)} LIKE 'AES2:%'";
            using (var cmd = new SqlCommand(sql, cn) { CommandTimeout = 600 })
                return cmd.ExecuteScalar() != null;
        }

        // varchar/nvarchar columns long enough to hold an encrypted value, with the table's single-column primary key (if any).
        private static List<Column> TextColumns(SqlConnection cn)
        {
            const string sql = @"
SELECT s.name, t.name, c.name,
  (SELECT CASE WHEN COUNT(*) = 1 THEN MIN(pc.name) END
     FROM sys.indexes i
     JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.is_included_column = 0
     JOIN sys.columns pc ON pc.object_id = ic.object_id AND pc.column_id = ic.column_id
    WHERE i.object_id = t.object_id AND i.is_primary_key = 1)
FROM sys.tables t
JOIN sys.schemas s ON s.schema_id = t.schema_id
JOIN sys.columns c ON c.object_id = t.object_id
JOIN sys.types ty ON ty.user_type_id = c.user_type_id
WHERE ty.name IN ('varchar', 'nvarchar') AND (c.max_length = -1 OR c.max_length >= 60)
  AND t.is_ms_shipped = 0 AND t.name <> '_SchemaMigrations'";
            var list = new List<Column>();
            using (var cmd = new SqlCommand(sql, cn))
            using (var rd = cmd.ExecuteReader())
                while (rd.Read())
                    list.Add(new Column { Schema = rd.GetString(0), Table = rd.GetString(1), Name = rd.GetString(2), PkName = rd.IsDBNull(3) ? null : rd.GetString(3) });
            return list;
        }

        private static string Q(string identifier) => "[" + identifier.Replace("]", "]]") + "]";
    }
}
