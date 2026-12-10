using App.BL.AIAgent.GenericAgent.ApiProvider;
using APP.Components.EntityDto;

namespace APP.BL.Tests.AIAgent;

public class ImportMappingUiGateTests
{
    [Fact]
    public void NormalizeChoice_open_editor_and_auto_suggest()
    {
        Assert.Equal(
            ImportMappingUiGateBL.OpenEditorId,
            ImportMappingUiGateBL.NormalizeChoice(new AgentAskUserResponse
            {
                SelectedIds = new List<string> { "open_editor" }
            }));
        Assert.Equal(
            ImportMappingUiGateBL.AutoSuggestId,
            ImportMappingUiGateBL.NormalizeChoice(new AgentAskUserResponse
            {
                SelectedIds = new List<string> { "auto_suggest" }
            }));
    }

    [Fact]
    public void Remember_and_TryGet_roundtrip()
    {
        var key = "test-chat-" + Guid.NewGuid().ToString("N");
        ImportMappingUiGateBL.Remember(key, 42, ImportMappingUiGateBL.OpenEditorId);
        Assert.Equal(ImportMappingUiGateBL.OpenEditorId, ImportMappingUiGateBL.TryGet(key, 42));
        Assert.Null(ImportMappingUiGateBL.TryGet(key, 99));
    }

    [Fact]
    public void Open_editor_blocks_writes_until_mapping_plan_confirmed()
    {
        var key = "test-chat-" + Guid.NewGuid().ToString("N");
        ImportMappingUiGateBL.Remember(key, 7, ImportMappingUiGateBL.OpenEditorId);
        Assert.NotNull(ImportMappingUiGateBL.RefuseWriteUntilOpenEditorPlanConfirmed(key, 7, "ensure_tables"));
        ImportMappingUiGateBL.MarkMappingPlanConfirmed(key, 7);
        Assert.Null(ImportMappingUiGateBL.RefuseWriteUntilOpenEditorPlanConfirmed(key, 7, "ensure_tables"));
    }

    [Fact]
    public void Live_sample_gate_requires_capture_after_upsert()
    {
        var key = "test-chat-" + Guid.NewGuid().ToString("N");
        ApiLiveSampleGateBL.MarkUpsertNeedsCapture(key, 11);
        Assert.Contains("LIVE_SAMPLE_REQUIRED",
            ApiLiveSampleGateBL.RefuseCreateWithoutLiveSample(key, 11, hasJsonSampleData: true));
        ApiLiveSampleGateBL.MarkCaptured(key, 11);
        Assert.Null(ApiLiveSampleGateBL.RefuseCreateWithoutLiveSample(key, 11, hasJsonSampleData: true));
    }

    [Fact]
    public void Gate_prompt_names_action_code_and_parent_api_not_just_id()
    {
        var dto = new AppIntergrationSettingParameterExDto
        {
            Id = 3,
            ActionCode = "PLM_Material_GetAllR_ImportSetting",
            ParentOperationName = "PLM_Material_GetAllR",
            MappingInternalCode = "ApiTableImportSetting"
        };
        var prompt = ImportMappingUiGateBL.BuildGatePrompt(3, dto, "API Import Setting");
        Assert.Contains("PLM_Material_GetAllR_ImportSetting", prompt);
        Assert.Contains("PLM_Material_GetAllR", prompt);
        Assert.Contains("#3", prompt);
        Assert.DoesNotContain("(API Import Setting #3)", prompt); // old bare-id form
    }
}
