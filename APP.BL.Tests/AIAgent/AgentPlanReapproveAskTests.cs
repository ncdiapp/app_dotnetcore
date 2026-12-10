using App.BL.AIAgent.GenericAgent.Plugins;

namespace APP.BL.Tests.AIAgent;

public class AgentPlanReapproveAskTests
{
    [Fact]
    public void Detects_paragraph_approve_plan_after_steps_ui()
    {
        var prompt =
            "We have configured and verified the PLM integration...\n\n" +
            "Here is the proposed automated import plan:\n" +
            "1. Import Approach: Bulk staging import (Style 2 / Path B architecture).\n" +
            "Would you like to approve this plan and proceed with building the automated workflow?";
        var options = "[{\"id\":\"approve_plan\",\"display\":\"Approve Plan & Start Import\"},{\"id\":\"revise_plan\",\"display\":\"Revise Plan\"}]";
        Assert.True(AgentAskUserPlugin.LooksLikeAgentPlanReapproveAsk(prompt, options, null));
    }

    [Fact]
    public void Detects_confirm_agent_plan_context_key()
    {
        Assert.True(AgentAskUserPlugin.LooksLikeAgentPlanReapproveAsk(
            "Approve?", "[]", "confirm_agent_plan"));
    }

    [Fact]
    public void Does_not_block_filepath_or_preview_asks()
    {
        Assert.False(AgentAskUserPlugin.LooksLikeAgentPlanReapproveAsk(
            "Choose FilePath source type",
            "[{\"id\":\"server_file\",\"display\":\"Server file path\"}]",
            "import_filepath_source_type"));
        Assert.False(AgentAskUserPlugin.LooksLikeAgentPlanReapproveAsk(
            "Open Preview Tables?",
            "[{\"id\":\"yes\",\"display\":\"Open Preview\"},{\"id\":\"skip\",\"display\":\"Skip\"}]",
            null));
    }

    [Fact]
    public void Detects_style_1_vs_2_architecture_after_steps_approve()
    {
        var prompt =
            "To import all PLM material product details, here is the recommended architecture:\n" +
            "Style 1 — Call API on Form\nStyle 2 — Bulk Table Import (Recommended)";
        var options =
            "[{\"id\":\"style_2\",\"display\":\"Style 2 — Bulk Table Import (Recommended: Stage list & detail data directly into database tables, then loop detail loads)\"}," +
            "{\"id\":\"style_1\",\"display\":\"Style 1 — Call API on Form\"}]";
        Assert.True(AgentAskUserPlugin.LooksLikePostApproveImportArchitectureAsk(prompt, options));
    }
}
