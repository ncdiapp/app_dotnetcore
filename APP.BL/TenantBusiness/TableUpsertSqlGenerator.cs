using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace App.BL.TenantBusiness;

/// <summary>Immutable physical schema, independent of PLM and form metadata.</summary>
internal sealed record TableUpsertColumn(string Name, string Type, int MaxLength, int Precision, int Scale,
    bool Nullable, bool Identity, bool ReadOnly, int KeyOrdinal, bool HasDefault, string? Collation)
{
    internal string SqlType => Type switch
    {
        "nvarchar" or "nchar" => Type + "(" + (MaxLength == -1 ? "MAX" : (MaxLength / 2).ToString(CultureInfo.InvariantCulture)) + ")",
        "varchar" or "char" => Type + "(" + (MaxLength == -1 ? "MAX" : MaxLength.ToString(CultureInfo.InvariantCulture)) + ")",
        "decimal" or "numeric" => $"{Type}({Precision},{Scale})",
        "datetime2" or "datetimeoffset" or "time" => $"{Type}({Scale})",
        "float" => $"float({Precision})",
        _ => Type
    };
    internal bool IsText => Type is "nvarchar" or "nchar" or "varchar" or "char";
}

internal sealed record TableUpsertSchema(string Database, string Schema, string Table, string MetadataJson,
    IReadOnlyList<TableUpsertColumn> Columns)
{
    internal string QualifiedName => TableUpsertSqlGenerator.Quote(Schema) + "." + TableUpsertSqlGenerator.Quote(Table);
}

public sealed record TableUpsertSqlResult(string Sql, string TableName, IReadOnlyList<string> KeyColumns,
    int SourceRowCount, string SchemaFingerprint);

/// <summary>Pure, deterministic SQL Server generator. Never executes the generated SQL.</summary>
internal static class TableUpsertSqlGenerator
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private static readonly HashSet<string> SupportedTypes = new(StringComparer.Ordinal)
    {
        "nvarchar", "nchar", "varchar", "char", "tinyint", "smallint", "int", "bigint", "bit",
        "decimal", "numeric", "money", "smallmoney", "float", "real", "uniqueidentifier",
        "date", "time", "datetime", "smalldatetime", "datetime2", "datetimeoffset"
    };

    internal static string Quote(string name) => "[" + name.Replace("]", "]]") + "]";
    internal static string Literal(string value) => "N'" + value.Replace("'", "''") + "'";
    private static string Collation(TableUpsertColumn column)
    {
        if (column.Collation == null) return "DATABASE_DEFAULT";
        if (!Regex.IsMatch(column.Collation, @"^[A-Za-z0-9_]+$")) throw new ArgumentException("Invalid collation in table metadata.");
        return column.Collation;
    }

    internal static (string Schema, string Table) ParseTableName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Table name is required.");
        var parts = new List<string>();
        int index = 0;
        while (index < name.Length)
        {
            while (index < name.Length && char.IsWhiteSpace(name[index])) index++;
            var part = new StringBuilder();
            if (index < name.Length && name[index] == '[')
            {
                index++;
                bool closed = false;
                while (index < name.Length)
                {
                    char c = name[index++];
                    if (c != ']') part.Append(c);
                    else if (index < name.Length && name[index] == ']') { part.Append(']'); index++; }
                    else { closed = true; break; }
                }
                if (!closed) throw new ArgumentException("Unclosed bracket in table name.");
                while (index < name.Length && char.IsWhiteSpace(name[index])) index++;
                if (index < name.Length && name[index] != '.') throw new ArgumentException("Invalid qualified table name.");
            }
            else
            {
                int start = index;
                while (index < name.Length && name[index] != '.') index++;
                string token = name.Substring(start, index - start).Trim();
                if (!Regex.IsMatch(token, @"^[\p{L}_][\p{L}\p{N}_@$]*$"))
                    throw new ArgumentException("Use a local table name or schema.table; quote special identifiers with brackets.");
                part.Append(token);
            }
            string value = part.ToString();
            if (value.Length is 0 or > 128 || value.Any(char.IsControl) || value.EndsWith(' ') || value.StartsWith('#'))
                throw new ArgumentException("Invalid SQL Server table identifier.");
            parts.Add(value);
            if (index == name.Length) break;
            index++;
            if (index == name.Length) throw new ArgumentException("Missing table name after schema.");
        }
        return parts.Count switch
        {
            1 => ("dbo", parts[0]), 2 => (parts[0], parts[1]),
            _ => throw new ArgumentException("Only local schema.table names are supported; cross-database names are not accepted.")
        };
    }

    internal static TableUpsertSqlResult Generate(TableUpsertSchema schema, string jsonArray)
    {
        var keys = schema.Columns.Where(c => c.KeyOrdinal > 0).OrderBy(c => c.KeyOrdinal).ToArray();
        if (keys.Length == 0) throw new ArgumentException("TABLE_PRIMARY_KEY_REQUIRED: " + schema.QualifiedName);
        var identity = schema.Columns.SingleOrDefault(c => c.Identity);
        if (identity != null && (keys.Length != 1 || keys[0] != identity))
            throw new ArgumentException("Identity is supported only as the sole primary key.");
        if (keys.Any(c => c.ReadOnly)) throw new ArgumentException("Generated/read-only primary keys are not supported.");
        using var document = ParseArray(jsonArray);
        // Accept case-insensitive JSON names; metadata reader supplies exact SQL identifiers.
        // Case-only ambiguous schemas are rejected, rather than choosing an arbitrary column.
        if (schema.Columns.Select(c => c.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != schema.Columns.Count)
            throw new ArgumentException("Case-ambiguous target column names are not supported.");
        var lookup = schema.Columns.ToDictionary(c => c.Name, StringComparer.OrdinalIgnoreCase);
        var rows = new List<Dictionary<string, string?>>();
        var used = new HashSet<string>(keys.Select(c => c.Name), StringComparer.Ordinal);
        int rowNo = 0;
        foreach (var row in document.RootElement.EnumerateArray())
        {
            rowNo++;
            if (row.ValueKind != JsonValueKind.Object) throw new ArgumentException($"JSON row {rowNo} must be an object.");
            var values = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (var property in row.EnumerateObject())
            {
                if (!lookup.TryGetValue(property.Name, out var column))
                    throw new ArgumentException($"JSON row {rowNo}: unknown column '{property.Name}'.");
                if (values.ContainsKey(column.Name)) throw new ArgumentException($"JSON row {rowNo}: duplicate column '{column.Name}'.");
                if (column.ReadOnly) throw new ArgumentException($"JSON row {rowNo}: column '{column.Name}' is read-only.");
                if (!SupportedTypes.Contains(column.Type)) throw new ArgumentException($"Column '{column.Name}': unsupported SQL type '{column.Type}'.");
                try { values.Add(column.Name, Normalize(property.Value, column)); }
                catch (ArgumentException ex) { throw new ArgumentException($"JSON row {rowNo}, column '{column.Name}': {ex.Message}", ex); }
                used.Add(column.Name);
            }
            foreach (var key in keys)
                if ((!values.TryGetValue(key.Name, out var value) || value == null) && !(key.Identity && !values.ContainsKey(key.Name)))
                    throw new ArgumentException($"JSON row {rowNo}: primary key '{key.Name}' is required and cannot be null.");
            rows.Add(values);
        }
        var columns = schema.Columns.Where(c => used.Contains(c.Name)).ToArray();
        foreach (var column in columns)
            if (!SupportedTypes.Contains(column.Type)) throw new ArgumentException($"Unsupported key type '{column.Type}'.");
        string fingerprint = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(schema.MetadataJson)));
        TableUpsertSqlResult Result(string text) => new(text, schema.QualifiedName, keys.Select(k => k.Name).ToArray(), rows.Count, fingerprint);
        if (rows.Count == 0) return Result("SELECT 0 AS InsertedCount, 0 AS UpdatedCount;\n");

        var groups = rows.GroupBy(row => string.Join(",", columns.Select((c, i) => row.ContainsKey(c.Name) ? i.ToString(Invariant) : "-"))).ToArray();
        var payload = new List<object?[]>();
        int sourceRow = 0;
        for (int g = 0; g < groups.Length; g++)
            foreach (var row in groups[g])
                payload.Add(new object?[] { g, ++sourceRow }.Concat(columns.Select(c => row.GetValueOrDefault(c.Name))).ToArray());
        string Alias(TableUpsertColumn column) => "c" + Array.IndexOf(columns, column).ToString(Invariant);
        string Source(TableUpsertColumn column) => "s." + Quote(Alias(column));
        string target = schema.QualifiedName;
        string predicate = string.Join(" AND ", keys.Select(k => "t." + Quote(k.Name) + " = " + Source(k)));
        string NotExists() => $"NOT EXISTS (SELECT 1 FROM {target} AS t WITH (UPDLOCK, HOLDLOCK) WHERE {predicate})";
        var sql = new StringBuilder();
        sql.AppendLine($"IF DB_NAME() <> {Literal(schema.Database)} THROW 51000, N'Target database differs from generation context.', 1;");
        sql.AppendLine($"IF OBJECT_ID({Literal(target)}, N'U') IS NULL THROW 51000, N'Target table does not exist.', 1;");
        sql.AppendLine("DECLARE @ActualSchema NVARCHAR(MAX) = (" + AppTableDataSqlBL.SchemaQuery(Literal(target)) + ");");
        sql.AppendLine($"IF CONVERT(VARBINARY(MAX), @ActualSchema) <> CONVERT(VARBINARY(MAX), {Literal(schema.MetadataJson)}) THROW 51000, N'Target schema changed; regenerate the SQL.', 1;");
        sql.AppendLine("DECLARE @Json NVARCHAR(MAX) = " + Literal(JsonSerializer.Serialize(payload)) + ";");
        sql.AppendLine("DECLARE @Raw TABLE ([g] INT, [r] INT, " + string.Join(", ", columns.Select(c => Quote(Alias(c)) + " NVARCHAR(MAX)")) + ");");
        sql.AppendLine("INSERT INTO @Raw SELECT * FROM OPENJSON(@Json) WITH ([g] INT '$[0]', [r] INT '$[1]', " +
            string.Join(", ", columns.Select((c, i) => Quote(Alias(c)) + $" NVARCHAR(MAX) '$[{i + 2}]'")) + ");");
        foreach (var c in columns.Where(c => c.IsText))
        {
            string a = Quote(Alias(c));
            string collation = Collation(c);
            string converted = $"CONVERT({(c.Type is "varchar" or "char" ? "VARCHAR" : "NVARCHAR")}(MAX), {a} COLLATE {collation})";
            if (c.MaxLength >= 0)
                sql.AppendLine($"IF EXISTS (SELECT 1 FROM @Raw WHERE DATALENGTH({converted}) > {c.MaxLength}) THROW 51000, {Literal("String exceeds target length: " + c.Name)}, 1;");
            if (c.Type is "varchar" or "char")
                sql.AppendLine($"IF EXISTS (SELECT 1 FROM @Raw WHERE CONVERT(VARBINARY(MAX), CONVERT(NVARCHAR(MAX), {converted} COLLATE {collation})) <> CONVERT(VARBINARY(MAX), {a})) THROW 51000, {Literal("String cannot be represented in target code page: " + c.Name)}, 1;");
        }
        sql.AppendLine("DECLARE @Source TABLE ([g] INT, [r] INT, " + string.Join(", ", columns.Select(c => Quote(Alias(c)) + " " + c.SqlType +
            (c.IsText ? " COLLATE " + Collation(c) : "") + " NULL")) + ");");
        sql.AppendLine("INSERT INTO @Source SELECT [g], [r], " + string.Join(", ", columns.Select(c =>
            "CONVERT(" + c.SqlType + ", " + Quote(Alias(c)) + (c.IsText ? " COLLATE " + Collation(c) : "")
            + (c.Type is "date" or "time" or "datetime" or "smalldatetime" or "datetime2" or "datetimeoffset" ? ", 127" : "") + ")")) + " FROM @Raw;");
        sql.AppendLine("IF EXISTS (SELECT 1 FROM @Source WHERE " + string.Join(" AND ", keys.Select(k => Quote(Alias(k)) + " IS NOT NULL")) +
            " GROUP BY " + string.Join(", ", keys.Select(k => Quote(Alias(k)))) + " HAVING COUNT_BIG(*) > 1) THROW 51000, N'Duplicate source primary keys after SQL conversion/collation.', 1;");
        sql.AppendLine("DECLARE @OwnTransaction BIT = CASE WHEN @@TRANCOUNT = 0 THEN 1 ELSE 0 END, @InsertedCount INT = 0, @UpdatedCount INT = 0;");
        sql.AppendLine("IF @OwnTransaction = 1 BEGIN TRANSACTION; ELSE SAVE TRANSACTION JsonTableUpsert;");
        sql.AppendLine("BEGIN TRY");
        for (int g = 0; g < groups.Length; g++)
        {
            var supplied = columns.Where(c => groups[g].First().ContainsKey(c.Name)).ToArray();
            var updates = supplied.Where(c => c.KeyOrdinal == 0 && !c.Identity).ToArray();
            bool explicitIdentity = identity != null && supplied.Contains(identity);
            string filter = $"s.[g] = {g}";
            if (explicitIdentity)
                sql.AppendLine($"IF EXISTS (SELECT 1 FROM @Source AS s WHERE {filter} AND {NotExists()}) THROW 51000, N'Explicit identity key does not exist; omit the key to insert a new row.', 1;");
            if (updates.Length > 0)
            {
                sql.AppendLine($"UPDATE t WITH (UPDLOCK, HOLDLOCK) SET " + string.Join(", ", updates.Select(c => Quote(c.Name) + " = " + Source(c))) +
                    $" FROM {target} AS t INNER JOIN @Source AS s ON {predicate} WHERE {filter};");
                sql.AppendLine("SET @UpdatedCount += @@ROWCOUNT;");
            }
            if (explicitIdentity) continue;
            var missingRequired = schema.Columns.Where(c => !c.Nullable && !c.HasDefault && !c.Identity && !c.ReadOnly && !supplied.Contains(c)).ToArray();
            if (missingRequired.Length > 0)
                sql.AppendLine($"IF EXISTS (SELECT 1 FROM @Source AS s WHERE {filter} AND {NotExists()}) THROW 51000, " +
                    Literal("New rows require columns: " + string.Join(", ", missingRequired.Select(c => c.Name))) + ", 1;");
            var inserts = supplied.Where(c => !c.Identity).ToArray();
            if (inserts.Length > 0)
            {
                sql.AppendLine($"INSERT INTO {target} (" + string.Join(", ", inserts.Select(c => Quote(c.Name))) + ") SELECT " +
                    string.Join(", ", inserts.Select(Source)) + $" FROM @Source AS s WHERE {filter} AND {NotExists()};");
                sql.AppendLine("SET @InsertedCount += @@ROWCOUNT;");
            }
            else
            {
                sql.AppendLine($"DECLARE @Remaining{g} INT = (SELECT COUNT(*) FROM @Source AS s WHERE {filter});");
                sql.AppendLine($"WHILE @Remaining{g} > 0 BEGIN INSERT INTO {target} DEFAULT VALUES; SET @InsertedCount += 1; SET @Remaining{g} -= 1; END;");
            }
        }
        sql.AppendLine("IF @OwnTransaction = 1 COMMIT TRANSACTION;");
        sql.AppendLine("END TRY BEGIN CATCH");
        sql.AppendLine("IF @OwnTransaction = 1 AND XACT_STATE() <> 0 ROLLBACK TRANSACTION;");
        sql.AppendLine("ELSE IF @OwnTransaction = 0 AND XACT_STATE() = 1 ROLLBACK TRANSACTION JsonTableUpsert;");
        sql.AppendLine("THROW; END CATCH;");
        sql.AppendLine("SELECT @InsertedCount AS InsertedCount, @UpdatedCount AS UpdatedCount;");
        return Result(sql.ToString());
    }

    private static JsonDocument ParseArray(string json)
    {
        try
        {
            var doc = JsonDocument.Parse(json ?? "null");
            if (doc.RootElement.ValueKind == JsonValueKind.Array) return doc;
            doc.Dispose();
            throw new ArgumentException("Input must be a JSON object array, including [] for zero rows.");
        }
        catch (JsonException ex) { throw new ArgumentException("Invalid JSON array: " + ex.Message, ex); }
    }

    private static string? Normalize(JsonElement value, TableUpsertColumn column)
    {
        if (value.ValueKind == JsonValueKind.Null)
        {
            if (!column.Nullable) throw new ArgumentException("NULL is not allowed.");
            return null;
        }
        string text = value.ValueKind == JsonValueKind.String ? value.GetString()! : value.GetRawText();
        if (column.IsText)
        {
            if (column.Type is "nvarchar" or "nchar" && column.MaxLength >= 0 && text.Length > column.MaxLength / 2)
                throw new ArgumentException("String exceeds target length.");
            return text;
        }
        if (value.ValueKind is JsonValueKind.Object or JsonValueKind.Array) throw new ArgumentException("An object/array requires a text target column.");
        switch (column.Type)
        {
            case "tinyint": case "smallint": case "int": case "bigint":
                if (!BigInteger.TryParse(text, NumberStyles.Integer, Invariant, out var n)) throw new ArgumentException("Expected an integer.");
                (BigInteger min, BigInteger max) = column.Type switch
                {
                    "tinyint" => (byte.MinValue, byte.MaxValue), "smallint" => (short.MinValue, short.MaxValue),
                    "int" => (int.MinValue, int.MaxValue), _ => (long.MinValue, long.MaxValue)
                };
                if (n < min || n > max) throw new ArgumentException("Integer is outside the target range.");
                return n.ToString(Invariant);
            case "decimal": case "numeric":
                return NormalizeDecimal(text, column.Precision, column.Scale);
            case "money": case "smallmoney":
                string monetary = NormalizeDecimal(text, column.Precision, column.Scale);
                decimal amount = decimal.Parse(monetary, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, Invariant);
                decimal lower = column.Type == "money" ? -922337203685477.5808m : -214748.3648m;
                decimal upper = column.Type == "money" ? 922337203685477.5807m : 214748.3647m;
                if (amount < lower || amount > upper) throw new ArgumentException("Money is outside the target range.");
                return monetary;
            case "bit":
                if (text.Equals("true", StringComparison.OrdinalIgnoreCase) || text == "1") return "1";
                if (text.Equals("false", StringComparison.OrdinalIgnoreCase) || text == "0") return "0";
                throw new ArgumentException("Expected true/false or 1/0.");
            case "float": case "real":
                if (!double.TryParse(text, NumberStyles.Float, Invariant, out var number) || !double.IsFinite(number)
                    || ((column.Type == "real" || column.Precision <= 24) && !float.IsFinite((float)number)))
                    throw new ArgumentException("Expected a finite floating-point number in range.");
                return number.ToString("R", Invariant);
            case "uniqueidentifier":
                if (!Guid.TryParse(text, out var guid)) throw new ArgumentException("Invalid GUID.");
                return guid.ToString("D");
            case "time":
                if (!TimeSpan.TryParseExact(text, new[] { @"hh\:mm\:ss", @"hh\:mm\:ss\.FFFFFFF", @"hh\:mm" }, Invariant, out var time)
                    || time < TimeSpan.Zero || time >= TimeSpan.FromDays(1)) throw new ArgumentException("Expected an ISO time of day.");
                CheckFraction(time.Ticks, column.Scale);
                return time.ToString(@"hh\:mm\:ss\.fffffff", Invariant);
            case "datetimeoffset":
                if (!Regex.IsMatch(text, @"(?:Z|[+-]\d{2}:\d{2})$") || !DateTimeOffset.TryParse(text, Invariant, DateTimeStyles.None, out var offset))
                    throw new ArgumentException("Expected an ISO date/time with an explicit offset.");
                CheckFraction(offset.Ticks, column.Scale);
                return offset.ToString("O", Invariant);
            case "date": case "datetime": case "datetime2": case "smalldatetime":
                if (!Regex.IsMatch(text, @"^\d{4}-\d{2}-\d{2}(?:$|T| )") || Regex.IsMatch(text, @"(?:Z|[+-]\d{2}:\d{2})$")
                    || !DateTime.TryParse(text, Invariant, DateTimeStyles.None, out var date))
                    throw new ArgumentException("Expected an ISO date/time without a time-zone offset.");
                if (column.Type == "date" && date.TimeOfDay != TimeSpan.Zero) throw new ArgumentException("Date values cannot contain a nonzero time.");
                if (column.Type == "datetime2") CheckFraction(date.Ticks, column.Scale);
                if (column.Type == "datetime" && (date.Year < 1753 || date > System.Data.SqlTypes.SqlDateTime.MaxValue.Value
                    || new System.Data.SqlTypes.SqlDateTime(date).Value != date))
                    throw new ArgumentException("Value cannot be represented exactly as SQL datetime.");
                if (column.Type == "smalldatetime" && (date < new DateTime(1900, 1, 1) || date >= new DateTime(2079, 6, 7) || date.Ticks % TimeSpan.TicksPerMinute != 0))
                    throw new ArgumentException("Value cannot be represented exactly as SQL smalldatetime.");
                return date.ToString(column.Type == "date" ? "yyyy-MM-dd" : "yyyy-MM-ddTHH:mm:ss.fffffff", Invariant);
            default: throw new ArgumentException("Unsupported SQL type.");
        }
    }

    private static void CheckFraction(long ticks, int scale)
    {
        if (ticks % (long)Math.Pow(10, 7 - scale) != 0) throw new ArgumentException("Fractional seconds exceed target precision.");
    }

    private static string NormalizeDecimal(string text, int precision, int scale)
    {
        var match = Regex.Match(text.Trim(), @"^([+-]?)(\d+)(?:\.(\d+))?(?:[eE]([+-]?\d+))?$");
        if (!match.Success || (match.Groups[4].Success && (!int.TryParse(match.Groups[4].Value, out var e) || Math.Abs((long)e) > 1000)))
            throw new ArgumentException("Invalid decimal number.");
        int exponent = match.Groups[4].Success ? int.Parse(match.Groups[4].Value, Invariant) : 0;
        string digits = (match.Groups[2].Value + match.Groups[3].Value).TrimStart('0');
        if (digits.Length == 0) return "0";
        int fractional = match.Groups[3].Length - exponent;
        while (fractional > 0 && digits.EndsWith('0')) { digits = digits.Substring(0, digits.Length - 1); fractional--; }
        if (fractional > scale || Math.Max(0, digits.Length - fractional) > precision - scale)
            throw new ArgumentException($"Decimal exceeds precision {precision}, scale {scale}; rounding is not allowed.");
        string body = fractional <= 0 ? digits + new string('0', -fractional)
            : fractional >= digits.Length ? "0." + new string('0', fractional - digits.Length) + digits
            : digits.Insert(digits.Length - fractional, ".");
        return (match.Groups[1].Value == "-" ? "-" : "") + body;
    }
}
