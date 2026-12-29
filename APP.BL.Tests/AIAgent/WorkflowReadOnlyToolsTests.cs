using App.BL.AIAgent.GenericAgent;
using Microsoft.SemanticKernel;
using Newtonsoft.Json.Linq;

namespace APP.BL.Tests.AIAgent;

public class WorkflowReadOnlyToolsTests
{
    private static string Config(string type, string method) => new JObject
    {
        ["TypeName"] = type, ["MethodName"] = method
    }.ToString();

    [Theory]
    [InlineData("App.BL.AppBuilderAgent.Plugins.DataQueryPlugin", "ExecuteSql", true)]
    [InlineData("APP.BL.AppBuilderAgent.Plugins.DataQueryPlugin", "executeSQL", true)]
    [InlineData("App.BL.AppBuilderAgent.Plugins.DataQueryPlugin", "CheckTableExists", true)]
    [InlineData("App.BL.AppBuilderAgent.Plugins.SchemaBuilderPlugin", "GetTableSchema", true)]
    [InlineData("App.BL.AIAgent.GenericAgent.Plugins.SchemaContextPlugin", "GetDatabaseSchema", true)]
    [InlineData("App.BL.AIAgent.GenericAgent.Plugins.WorkflowConfigPlugin", "GetTasksHierarchy", true)]
    [InlineData("App.BL.AIAgent.GenericAgent.Plugins.FormConfigPlugin", "GetCommandDetail", true)]
    [InlineData("App.BL.AIAgent.GenericAgent.Plugins.AgentFilePlugin", "Read", true)]
    [InlineData("App.BL.AppBuilderAgent.Plugins.SchemaBuilderPlugin", "CreateDatabaseTable", false)]
    [InlineData("App.BL.AppBuilderAgent.Plugins.DataQueryPlugin", "InsertMockupData", false)]
    [InlineData("App.BL.AIAgent.GenericAgent.Plugins.FormConfigPlugin", "UpsertCommand", false)]
    [InlineData("App.BL.AIAgent.GenericAgent.Plugins.AgentFilePlugin", "Write", false)]
    [InlineData("App.BL.AIAgent.GenericAgent.Plugins.AgentFilePlugin", "ExecuteAgentSqlFile", false)]
    [InlineData("Custom.Plugin", "GetAndUpdateWorkflow", false)]
    public void Execution_identity_controls_reads_not_a_reassuring_tool_name(string type, string method, bool allowed)
    {
        Assert.Equal(allowed, WorkflowReadOnlyTools.IsAllowed("BuiltIn", Config(type, method)));
        Assert.False(WorkflowReadOnlyTools.IsAllowed("ExternalDll", Config(type, method)));
        Assert.False(WorkflowReadOnlyTools.IsAllowed("Sql", Config(type, method)));
    }

    [Theory]
    [InlineData("SELECT TOP (1) EntityMetaData FROM dbo.PlmImportQuery_EntityTable", true)]
    [InlineData("SELECT j.[key], j.value FROM dbo.PlmImportQuery_EntityTable e CROSS APPLY OPENJSON(e.EntityMetaData, '$.Relations') j", true)]
    [InlineData("SELECT 'INSERT; DROP TABLE Workflow' AS Example -- not executable SQL\n;", true)]
    [InlineData("SELECT name FROM sys.tables WHERE name LIKE 'Plm[_]%'", true)]
    [InlineData("SELECT * INTO dbo.PersistedCopy FROM dbo.PlmImportQuery_EntityTable", false)]
    [InlineData("SELECT NEXT VALUE FOR dbo.MySequence", false)]
    [InlineData("SELECT 1; DELETE dbo.PlmImportQuery_EntityTable", false)]
    [InlineData("EXEC dbo.BuildWorkflow", false)]
    [InlineData("UPDATE dbo.PlmImportQuery_EntityTable SET EntityMetaData = '{}'", false)]
    [InlineData("SELECT FROM", false)]
    [InlineData("", false)]
    public void Analysis_queries_can_read_metadata_but_cannot_write_even_through_select(string sql, bool allowed)
    {
        Assert.Equal(allowed, WorkflowReadOnlyTools.IsReadOnlySelect(sql));
        var error = WorkflowReadOnlyTools.ValidateArguments(Config("App.BL.AppBuilderAgent.Plugins.DataQueryPlugin", "ExecuteSql"),
            new Dictionary<string, string> { ["sql"] = sql });
        Assert.Equal(allowed, error == null);
    }

    [Fact]
    public async Task Kernel_keeps_vetted_reads_and_removes_plan_handoff_write_and_unknown_mcp_tools()
    {
        var writes = 0;
        var kernel = Kernel.CreateBuilder().Build();
        kernel.Plugins.AddFromFunctions("local", new[]
        {
            KernelFunctionFactory.CreateFromMethod(() => "schema", "get_table_schema"),
            KernelFunctionFactory.CreateFromMethod(() => "answer", "ask_user"),
            KernelFunctionFactory.CreateFromMethod(() => ++writes, "workflow_apply_configuration"),
            KernelFunctionFactory.CreateFromMethod(() => ++writes, "agent_plan_advance"),
            KernelFunctionFactory.CreateFromMethod(() => ++writes, "propose_specialist_handoff")
        });
        // A remote tool using the same name as a local read is not implicitly trusted.
        kernel.Plugins.AddFromFunctions("remote", new[]
        {
            KernelFunctionFactory.CreateFromMethod(() => ++writes, "get_table_schema")
        });
        var allow = kernel.Plugins["local"].Where(f => f.Name == "get_table_schema" || f.Name == "ask_user").ToHashSet();
        WorkflowReadOnlyTools.RestrictKernel(kernel, allow);

        Assert.Single(kernel.Plugins);
        Assert.Equal(new[] { "ask_user", "get_table_schema" }, kernel.Plugins.SelectMany(p => p).Select(f => f.Name).Order().ToArray());
        Assert.Equal("schema", (await kernel.InvokeAsync("local", "get_table_schema")).GetValue<string>());
        Assert.Equal(0, writes);
    }

    [Theory]
    [InlineData("bad json")]
    [InlineData("{}")]
    [InlineData("null")]
    public void Missing_or_invalid_tool_contract_is_not_exposed(string config)
    {
        Assert.False(WorkflowReadOnlyTools.IsAllowed("BuiltIn", config));
    }

    [Fact]
    public void Sql_checks_follow_the_same_case_insensitive_resolution_as_the_builtin_executor()
    {
        Assert.NotNull(WorkflowReadOnlyTools.ValidateArguments(
            Config("APP.BL.AppBuilderAgent.Plugins.DataQueryPlugin", "executeSQL"),
            new Dictionary<string, string> { ["SQL"] = "SELECT * INTO dbo.NewTable FROM sys.tables" }));
    }
}
