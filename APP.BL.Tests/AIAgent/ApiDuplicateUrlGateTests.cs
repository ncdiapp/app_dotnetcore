using App.BL.AIAgent.GenericAgent.ApiProvider;

namespace APP.BL.Tests.AIAgent;

public class ApiDuplicateUrlGateTests
{
    [Theory]
    [InlineData("http://localhost/PlmAg/webapi/DataExchange/Material_GetAllR",
        "http://localhost/PlmAg/webapi/DataExchange/Material_GetAllR/")]
    [InlineData("http://localhost/a?x=1", "http://localhost/a?y=2")]
    [InlineData("HTTP://LocalHost/Path", "http://localhost/path")]
    public void NormalizeApiUrlForCompare_ignores_slash_query_case(string a, string b)
    {
        Assert.Equal(
            ApiIntegrationConfigBL.NormalizeApiUrlForCompare(a),
            ApiIntegrationConfigBL.NormalizeApiUrlForCompare(b));
    }

    [Fact]
    public void NormalizeApiUrlForCompare_different_paths_stay_different()
    {
        Assert.NotEqual(
            ApiIntegrationConfigBL.NormalizeApiUrlForCompare(
                "http://localhost/PlmAg/webapi/DataExchange/Material_GetAllR"),
            ApiIntegrationConfigBL.NormalizeApiUrlForCompare(
                "http://localhost/PlmAg/webapi/Plm/Product/getMaterial"));
    }
}
