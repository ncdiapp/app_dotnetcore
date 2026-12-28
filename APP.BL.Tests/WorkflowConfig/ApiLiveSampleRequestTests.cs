using App.BL.AIAgent.GenericAgent.ApiProvider;
using APP.Components.EntityDto;
using Newtonsoft.Json;

namespace APP.BL.Tests.WorkflowConfig;

public class ApiLiveSampleRequestTests
{
    private static AppIntergrationSettingParameterExDto Api(string method = "Get") => new()
    {
        HttpMethd = method,
        JsonSampleData = "[{\"Name\":\"previous real response\"}]",
        APIConfigParameters = new()
        {
            BaseUrl = "http://localhost",
            Url = "/PlmAg/webapi/DataCollection/Entity/{{PathParams.entityId}}",
            PathParams = new() { ["entityId"] = "" },
            QueryParams = new() { ["includeInactive"] = "false" },
            Headers = new() { ["X-Test"] = "preserve" }
        }
    };

    [Fact]
    public void Get_request_body_cannot_overwrite_a_response_even_when_capture_would_fail()
    {
        var dto = Api();
        var before = JsonConvert.SerializeObject(dto);
        var error = ApiLiveSampleRequestBL.Prepare(dto, samplePayloadJson: "{\"entityId\":\"4\"}");
        Assert.Contains("samplePathParamsJson", error);
        Assert.Equal(before, JsonConvert.SerializeObject(dto));
    }

    [Theory]
    [InlineData("{\"entityId\":\"4\"}", "4")]
    [InlineData("{\"entityId\":17}", "17")]
    public void Sample_path_and_query_inputs_prepare_a_live_request_without_becoming_response_data(string json, string expected)
    {
        var dto = Api();
        var response = dto.JsonSampleData;
        Assert.Null(ApiLiveSampleRequestBL.Prepare(dto, samplePathParamsJson: json,
            sampleQueryParamsJson: "{\"page\":2}"));
        Assert.Equal(expected, dto.APIConfigParameters.PathParams["entityId"]);
        Assert.Equal("2", dto.APIConfigParameters.QueryParams["page"]);
        Assert.Equal("false", dto.APIConfigParameters.QueryParams["includeInactive"]);
        Assert.Equal("preserve", dto.APIConfigParameters.Headers["X-Test"]);
        Assert.EndsWith("{{PathParams.entityId}}", dto.APIConfigParameters.Url);
        Assert.Equal(response, dto.JsonSampleData);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("{}", null)]
    [InlineData("[]", null)]
    [InlineData("{\"entityId\":null}", null)]
    [InlineData("{\"entityId\":{\"value\":4}}", null)]
    [InlineData("{\"entityId\":\"\"}", null)]
    [InlineData("{\"entityId\":\"{{Field.102}}\"}", null)]
    [InlineData("{\"entityId\":\"[GlobalTF_102_UserDefinedField1]\"}", null)]
    [InlineData("{\"entityId\":\"4\"}", "{\"page\":null}")]
    public void Invalid_or_missing_samples_fail_before_mutating_any_saved_configuration(string? paths, string? queries)
    {
        var dto = Api();
        var before = JsonConvert.SerializeObject(dto);
        Assert.NotNull(ApiLiveSampleRequestBL.Prepare(dto, samplePathParamsJson: paths, sampleQueryParamsJson: queries));
        Assert.Equal(before, JsonConvert.SerializeObject(dto));
    }

    [Fact]
    public void Existing_concrete_path_sample_is_supported_without_override()
    {
        var dto = Api();
        var cfg = dto.APIConfigParameters;
        cfg.PathParams["entityId"] = "4";
        dto.APIConfigParameters = cfg;
        Assert.Null(ApiLiveSampleRequestBL.Prepare(dto));
        Assert.Equal("4", dto.APIConfigParameters.PathParams["entityId"]);
    }

    [Theory]
    [InlineData("Post")]
    [InlineData("Put")]
    public void Write_request_body_remains_supported_and_is_unchanged_on_invalid_sample_input(string method)
    {
        var dto = Api(method);
        var before = JsonConvert.SerializeObject(dto);
        var body = "{\"Name\":\"request\"}";
        Assert.NotNull(ApiLiveSampleRequestBL.Prepare(dto, body, "{}"));
        Assert.Equal(before, JsonConvert.SerializeObject(dto));
        Assert.Null(ApiLiveSampleRequestBL.Prepare(dto, body, "{\"entityId\":\"4\"}"));
        Assert.Equal(body, dto.JsonSampleData);
    }
}
