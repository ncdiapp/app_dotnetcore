using App.BL;
using Newtonsoft.Json.Linq;

namespace APP.BL.Tests.Integration;

public class StagingTableImportNamingTests
{
    [Fact]
    public void Suggest_root_from_action_code_strips_import_setting_suffix()
    {
        var name = AppIntergrationSettingBL.SuggestStagingRootPropertyNameFromActionCode(
            "PLM_Material_GetAllR ImportSetting");
        Assert.Equal("PLM_Material_GetAllR", name);
    }

    [Fact]
    public void Unique_table_prefix_prefers_action_code_over_shared_provider_prefix()
    {
        var prefix = AppIntergrationSettingBL.SuggestUniqueTablePrefixForApiImportSetting(
            "PLM_Material_GetAllR", "PLM");
        Assert.Equal("PLM_Material_GetAllR", prefix);
        Assert.NotEqual("PLM", prefix);
    }

    [Fact]
    public void Normalize_array_uses_action_code_wrap_not_RootObject()
    {
        var json = AppIntergrationSettingBL.NormalizeJsonSampleDataForStagingTableImport(
            "[{\"referenceid\":1},{\"referenceid\":2}]",
            "PLM_Material_GetAllR");
        var jo = JObject.Parse(json);
        Assert.True(jo.ContainsKey("PLM_Material_GetAllR"));
        Assert.False(jo.ContainsKey(AppIntergrationSettingBL.StagingTableImportRootObjectPropertyName));
        Assert.Equal(JTokenType.Array, jo["PLM_Material_GetAllR"]!.Type);
    }

    [Fact]
    public void Normalize_array_without_preferred_name_falls_back_to_RootObject()
    {
        var json = AppIntergrationSettingBL.NormalizeJsonSampleDataForStagingTableImport("[1,2]");
        var jo = JObject.Parse(json);
        Assert.True(jo.ContainsKey(AppIntergrationSettingBL.StagingTableImportRootObjectPropertyName));
    }

    [Fact]
    public void Resolve_wrap_prefers_legacy_RootObject_then_single_property()
    {
        Assert.Equal(
            AppIntergrationSettingBL.StagingTableImportRootObjectPropertyName,
            AppIntergrationSettingBL.ResolveStagingRootWrapPropertyName(new[] { "a", "RootObject", "b" }));
        Assert.Equal(
            "PLM_Material_GetAllR",
            AppIntergrationSettingBL.ResolveStagingRootWrapPropertyName(new[] { "PLM_Material_GetAllR" }));
        Assert.Null(AppIntergrationSettingBL.ResolveStagingRootWrapPropertyName(new[] { "a", "b" }));
    }
}
