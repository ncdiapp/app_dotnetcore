using ExchangeBL;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using NJsonSchema;

namespace APP.BL.Tests.Integration;

public class TSqlTemplateGenerationTests
{
    [Fact]
    public void GenerateFile_RendersCreateAndAlterSqlFromEmbeddedTemplates()
    {
        var generator = CreateGenerator();

        var sql = generator.GenerateFile();

        Assert.Contains("CREATE TABLE [dbo].[ImportTest___Product]", sql);
        Assert.Contains("ALTER TABLE [ImportTest___Product] ADD [Name]", sql);
        Assert.Contains("ALTER TABLE [ImportTest___Product] ALTER COLUMN [Name]", sql);
        Assert.Contains("IDENTITY(1,1)", sql);
        Assert.DoesNotContain("[Mapping___Key___Id]", sql);
        AssertValidSql(sql);
    }

    [Theory]
    [InlineData(EnumSqlScriptCRUDType.Insert, "INSERT INTO [dbo].[ImportTest___Product]")]
    [InlineData(EnumSqlScriptCRUDType.Select, "SELECT InternalKeyId,")]
    [InlineData(EnumSqlScriptCRUDType.UpdateKey, "WHERE InternalKeyId = @InternalKeyId")]
    public void GenerateScripts_RendersImportAndExportSqlFromEmbeddedTemplates(
        EnumSqlScriptCRUDType scriptType, string expectedSql)
    {
        var generator = CreateGenerator();

        var sql = Assert.Single(generator.GenerateScripts(scriptType)).Value;

        Assert.Contains(expectedSql, sql);
        Assert.Contains("[Id]", sql);
        Assert.DoesNotContain("Mapping___Key___Id", sql);
        AssertValidSql(sql);
    }

    private static TSqlGenerator CreateGenerator()
    {
        var schema = new JsonSchema
        {
            Title = "Product",
            Type = JsonObjectType.Object,
            TableName = "Product",
            JsonSqlServerTypeName = "SqlServer"
        };
        schema.Properties["Id"] = new JsonSchemaProperty
        {
            Type = JsonObjectType.Integer,
            IsRequired = true
        };
        schema.Properties["Name"] = new JsonSchemaProperty
        {
            Type = JsonObjectType.String,
            MaxLength = 80
        };
        schema.Properties["Mapping___Key___Id"] = new JsonSchemaProperty
        {
            Type = JsonObjectType.Integer
        };

        return new TSqlGenerator(schema, new TSqlGeneratorSettings("ImportTest"));
    }

    private static void AssertValidSql(string sql)
    {
        var parser = new TSql160Parser(initialQuotedIdentifiers: true);
        parser.Parse(new StringReader(sql), out var errors);

        Assert.True(errors.Count == 0,
            string.Join(Environment.NewLine, errors.Select(error =>
                $"Line {error.Line}, column {error.Column}: {error.Message}"))
            + Environment.NewLine + sql);
    }
}
