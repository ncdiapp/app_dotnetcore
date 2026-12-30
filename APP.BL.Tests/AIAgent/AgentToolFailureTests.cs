using App.BL.AIAgent.GenericAgent;

namespace APP.BL.Tests.AIAgent;

public class AgentToolFailureTests
{
    [Theory]
    [InlineData("{\"Error\":\"Default Source File not found.\"}", true)]
    [InlineData("{\"error\":\"missing\"}", true)]
    [InlineData("{\"ok\":false,\"Error\":\"missing\"}", true)]
    [InlineData("{\"IsSuccess\":\"false\"}", true)]
    [InlineData("{\"Ok\":false}", true)]
    [InlineData("{\"ok\":true,\"Error\":\"business field\"}", false)]
    [InlineData("{\"IsSuccess\":\"true\",\"Error\":\"business field\"}", false)]
    [InlineData("{\"Error\":null}", false)]
    [InlineData("{\"Error\":\"\"}", false)]
    [InlineData("{\"Content\":\"file contents\"}", false)]
    [InlineData("not JSON", false)]
    public void Tool_failures_include_legacy_error_results_but_honor_explicit_success(string result, bool failure)
        => Assert.Equal(failure, AgentThinkNarrator.IsSoftFailure(result));
}
