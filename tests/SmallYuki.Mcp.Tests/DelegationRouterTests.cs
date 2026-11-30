using SmallYuki.Mcp;

namespace SmallYuki.Mcp.Tests;

public sealed class DelegationRouterTests
{
    [Fact]
    public void Accepted_router_kinds_have_exactly_one_schema_executor_contract()
    {
        Assert.Empty(DelegationRouter.AcceptedKinds.Except(SchemaMicroSkillSchemas.SupportedKinds));
        Assert.Empty(SchemaMicroSkillSchemas.SupportedKinds.Except(DelegationRouter.AcceptedKinds));
    }

    [Fact]
    public void Known_microtask_is_accepted_without_model_classification()
    {
        var route = DelegationRouter.Route(new DelegationTaskCard("make_test_matrix", "Подготовить тесты", "Короткий контракт", "JSON matrix", "codex"));

        Assert.True(route.IsAccepted);
        Assert.Equal("deterministic-router", route.Provenance);
        Assert.Equal(480, route.MaximumTokens);
    }

    [Fact]
    public void Unknown_or_unbounded_card_is_escalated_before_model_work()
    {
        var unknown = DelegationRouter.Route(new DelegationTaskCard("deploy", "Опубликовать", "", "result"));
        var incomplete = DelegationRouter.Route(new DelegationTaskCard("summary", "Сжать", "текст", null));

        Assert.Equal(DelegationEscalationCode.UnsupportedKind, unknown.EscalationCode);
        Assert.Equal(DelegationEscalationCode.MissingExpectedContract, incomplete.EscalationCode);
    }
}
