using SmallYuki.Mcp;

namespace SmallYuki.Mcp.Tests;

/// <summary>Checks request intent independently of domain names, generated answers, and model availability.</summary>
public sealed class ConversationRoutingTests
{
    [Theory]
    [InlineData("Что такое MWR?")]
    [InlineData("What is XYZ?")]
    [InlineData("Что означает QZ17?")]
    public void Bare_abbreviations_request_a_field_without_an_extra_model_call(string question)
    {
        Assert.True(ConversationRequestIntent.NeedsSubjectArea(question, null));
        Assert.False(ConversationRequestIntent.NeedsSubjectArea(question,
            new ChatConversationContext([new("A related topic", "A prior answer")], null, 29, 256, 29)));
    }

    [Theory]
    [InlineData("Что такое MWR в финансах?")]
    [InlineData("Как работает OAuth?")]
    [InlineData("Explain code from src/Service.cs")]
    public void Supplied_subject_areas_and_regular_explanations_do_not_use_the_clarification_prompt(string question)
    {
        Assert.False(ConversationRequestIntent.NeedsSubjectArea(question, null));
    }

    [Theory]
    [InlineData("Что такое code review?")]
    [InlineData("Объясни analysis и decision в тексте")]
    [InlineData("What is an implementation plan?")]
    [InlineData("Как работает HTTP/2 API?")]
    [InlineData("Объясни API/SDK простыми словами")]
    [InlineData("Что такое TCP/IP?")]
    public void Mentioning_a_scenario_does_not_execute_it(string question)
    {
        Assert.True(ConversationRequestIntent.IsInformational(question));
        Assert.False(TaskScenarioSelector.Select(question).UsesScenario);
    }

    [Theory]
    [InlineData("Объясни деплой и затем опубликуй приложение")]
    [InlineData("Explain authentication; install the dependencies")]
    [InlineData("Расскажи про код. Удали файл config.json")]
    [InlineData("Объясни, где ошибка в нашем проекте")]
    [InlineData("How does this method work in the repository?")]
    [InlineData("Explain OAuth and configure authentication")]
    [InlineData("Объясни OAuth и настрой авторизацию")]
    [InlineData("Explain OAuth, add authentication.")]
    [InlineData("Объясни OAuth, добавь авторизацию.")]
    [InlineData("Объясни API в текущем проекте")]
    [InlineData("Explain code from src/Service.cs")]
    [InlineData("Объясни код файла Program.cs")]
    public void Mixed_actions_and_source_navigation_keep_the_existing_route(string request)
    {
        Assert.False(ConversationRequestIntent.IsInformational(request));
    }

    [Theory]
    [InlineData("Объясни OAuth и настрой авторизацию")]
    [InlineData("Explain OAuth, add authentication.")]
    public void A_mixed_request_cannot_gain_unavailable_authority(string request)
    {
        Assert.False(TaskDecompositionPolicy.Assess(request, false).IsWithinLocalCapability);
    }

    [Fact]
    public void Explicit_manual_scenarios_are_preserved()
    {
        var selection = TaskScenarioSelector.Select("/review Что такое code review?");
        Assert.Equal(TaskScenarioSelectionSource.Manual, selection.Source);
        Assert.True(selection.UsesScenario);
        Assert.Equal("review", selection.ScenarioId);
    }
}
