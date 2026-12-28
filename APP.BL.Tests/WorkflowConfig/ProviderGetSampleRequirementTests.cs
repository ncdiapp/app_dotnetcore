using App.BL.AIAgent.GenericAgent.ApiProvider;
using App.BL.AIAgent.GenericAgent.Plugins;
using APP.Components.EntityDto;
using Newtonsoft.Json.Linq;

namespace APP.BL.Tests.WorkflowConfig;

public class ProviderGetSampleRequirementTests
{
    private static AppIntergrationSettingParameterExDto Api() => new()
    {
        Id = 7, IntergrationSettingId = 2, HttpMethd = "Get",
        JsonSampleData = "[{\"old\":true}]", JsonSchema = "{\"type\":\"array\"}",
        APIConfigParameters = new()
        {
            BaseUrl = "http://localhost", Url = "/Entity/{{PathParams.entityId}}",
            PathParams = new() { ["entityId"] = "4" }
        }
    };

    [Fact]
    public void Every_provider_Get_save_requires_fresh_capture_instead_of_reusing_an_old_or_invented_sample()
    {
        var api = Api();
        Assert.Null(ApiLiveSampleGateBL.PrepareForSave(api));
        Assert.Null(api.JsonSampleData);
        Assert.Null(api.JsonSchema);
        Assert.Equal("4", api.APIConfigParameters.PathParams["entityId"]);
        // Persistent absence also blocks mapping after a new chat or process restart.
        Assert.Contains("LIVE_SAMPLE_REQUIRED", ApiLiveSampleGateBL.RefuseMappingWithoutLiveSample(null, api));
    }

    [Fact]
    public void Missing_sample_input_blocks_save_without_destroying_existing_response()
    {
        var api = Api();
        var config = api.APIConfigParameters;
        config.PathParams["entityId"] = "";
        api.APIConfigParameters = config;
        Assert.Contains("entityId", ApiLiveSampleGateBL.PrepareForSave(api));
        Assert.Equal("[{\"old\":true}]", api.JsonSampleData);
    }

    [Theory]
    [InlineData(false, true, true, true)]
    [InlineData(true, false, true, true)]
    [InlineData(true, true, false, true)]
    [InlineData(true, true, true, false)]
    public void Failed_or_incomplete_capture_never_reports_successful_setup(bool ok, bool captured, bool sample, bool schema)
    {
        var result = JObject.Parse(ApiIntegrationConfigPlugin.FormatGetSetupResult(
            JObject.FromObject(new { saved = true, settingParameterId = 7, ok = true, IsSuccess = true }),
            JObject.FromObject(new { ok, captured, hasJsonSampleData = sample, hasJsonSchema = schema, error = "capture incomplete" })));
        Assert.False(result.Value<bool>("ok"));
        Assert.False(result.Value<bool>("IsSuccess"));
        Assert.False(result.Value<bool>("readyForMapping"));
        Assert.False(result.Value<bool>("configurationComplete"));
        Assert.True(result.Value<bool>("saved"));
        Assert.Equal(7, result.Value<int>("settingParameterId"));
        Assert.Equal("capture incomplete", result.Value<string>("error"));
    }

    [Fact]
    public void Successful_live_capture_is_ready_for_mapping_without_an_additional_capture_step()
    {
        var result = JObject.Parse(ApiIntegrationConfigPlugin.FormatGetSetupResult(
            new JObject { ["settingParameterId"] = 7 },
            JObject.FromObject(new { ok = true, captured = true, hasJsonSampleData = true, hasJsonSchema = true })));
        Assert.True(result.Value<bool>("ok"));
        Assert.True(result.Value<bool>("IsSuccess"));
        Assert.True(result.Value<bool>("readyForMapping"));
        Assert.True(result.Value<bool>("configurationComplete"));
        Assert.Null(ApiLiveSampleGateBL.RefuseMappingWithoutLiveSample(null, Api()));
    }

    [Theory]
    [InlineData(null, "{}")]
    [InlineData("[]", null)]
    [InlineData("invalid JSON", "{}")]
    public void Missing_or_invalid_persisted_response_blocks_all_dependent_mapping(string? sample, string? schema)
    {
        var api = Api();
        api.JsonSampleData = sample;
        api.JsonSchema = schema;
        Assert.Contains("LIVE_SAMPLE_REQUIRED", ApiLiveSampleGateBL.RefuseMappingWithoutLiveSample("new-chat", api));
    }

    [Fact]
    public void Pending_capture_cannot_be_bypassed_with_existing_json_and_schema()
    {
        var api = Api();
        var chat = Guid.NewGuid().ToString();
        ApiLiveSampleGateBL.MarkUpsertNeedsCapture(chat, 7);
        Assert.NotNull(ApiLiveSampleGateBL.RefuseMappingWithoutLiveSample(chat, api));
        ApiLiveSampleGateBL.MarkCaptured(chat, 7);
        Assert.Null(ApiLiveSampleGateBL.RefuseMappingWithoutLiveSample(chat, api));
    }

    [Theory]
    [InlineData("Post", 2)]
    [InlineData("Put", 2)]
    [InlineData("Get", 1)]
    public void Provider_Get_requirement_does_not_change_write_bodies_or_generated_app_data_apis(string method, int provider)
    {
        var api = Api();
        api.HttpMethd = method;
        api.IntergrationSettingId = provider;
        Assert.Null(ApiLiveSampleGateBL.PrepareForSave(api));
        Assert.Equal("[{\"old\":true}]", api.JsonSampleData);
        api.JsonSampleData = null;
        api.JsonSchema = null;
        Assert.Null(ApiLiveSampleGateBL.RefuseMappingWithoutLiveSample(null, api));
    }
}
