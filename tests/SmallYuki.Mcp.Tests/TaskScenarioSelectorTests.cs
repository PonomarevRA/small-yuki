using SmallYuki.Mcp;

namespace SmallYuki.Mcp.Tests;

/// <summary>Locks deterministic scenario routing before any model-facing component is selected.</summary>
public sealed class TaskScenarioSelectorTests
{
    [Theory]
    [InlineData("Пожалуйста, проверь код обработчика", "review")]
    [InlineData("Please summarize these release notes", "summarize")]
    [InlineData("Проанализируй ограничения локальной модели", "analyze")]
    [InlineData("Create a roadmap for the migration", "plan")]
    [InlineData("Составь план реализации игры рыбалка", "plan")]
    public void Unique_Russian_or_English_builtin_keyword_selects_the_matching_scenario(string message, string scenarioId)
    {
        var result = TaskScenarioSelector.Select(message);

        Assert.Equal(TaskScenarioSelectionSource.Automatic, result.Source);
        Assert.Equal(scenarioId, result.ScenarioId);
        Assert.Equal(message, result.Task);
        Assert.True(result.UsesScenario);
    }

    [Theory]
    [InlineData("/review Проверь diff на регрессии", "review", "Проверь diff на регрессии")]
    [InlineData(" /scenario summarize Сделай краткое резюме", "summarize", "Сделай краткое резюме")]
    public void Manual_command_is_stripped_before_it_becomes_the_scenario_task(string message, string scenarioId, string task)
    {
        var result = TaskScenarioSelector.Select(message);

        Assert.Equal(TaskScenarioSelectionSource.Manual, result.Source);
        Assert.Equal(scenarioId, result.ScenarioId);
        Assert.Equal(task, result.Task);
        Assert.True(result.UsesScenario);
    }

    [Fact]
    public void Product_name_without_an_existing_unique_keyword_falls_back_to_orchestration()
    {
        var result = TaskScenarioSelector.Select("Проверь внешнюю интеграцию в этом коде");

        Assert.Equal(TaskScenarioSelectionSource.Orchestration, result.Source);
        Assert.Null(result.ScenarioId);
        Assert.False(result.UsesScenario);
    }

    [Fact]
    public void Explicit_project_update_has_precedence_over_a_manual_scenario()
    {
        var result = TaskScenarioSelector.Select("/review Обнови стартовую страницу", prepareFileUpdate: true);

        Assert.Equal(TaskScenarioSelectionSource.ProjectFileUpdate, result.Source);
        Assert.Null(result.ScenarioId);
        Assert.False(result.UsesScenario);
    }

    [Theory]
    [InlineData("review and summarize this change")]
    [InlineData("Расскажи о текущем состоянии")]
    [InlineData("Run release-check against the change")]
    public void Ambiguous_unknown_and_custom_names_do_not_trigger_automatic_scenarios(string message)
    {
        var result = TaskScenarioSelector.Select(message);

        Assert.Equal(TaskScenarioSelectionSource.Orchestration, result.Source);
        Assert.Null(result.ScenarioId);
        Assert.False(result.UsesScenario);
    }

    [Theory]
    [InlineData("/unknown Проверь изменение")]
    [InlineData("/review")]
    [InlineData("/scenario review")]
    [InlineData("/review\n")]
    public void Invalid_manual_command_rejects_before_any_scenario_can_run(string message)
    {
        Assert.Throws<ArgumentException>(() => TaskScenarioSelector.Select(message));
    }

    [Fact]
    public void Read_only_mcp_selector_returns_the_same_deterministic_selection_without_a_model_dependency()
    {
        var result = YukiMcpTools.SelectTaskScenario("/decision Выбери вариант с меньшим риском");

        Assert.Equal(TaskScenarioSelectionSource.Manual, result.Source);
        Assert.Equal("decision", result.ScenarioId);
        Assert.Equal("Выбери вариант с меньшим риском", result.Task);

        var method = typeof(YukiMcpTools).GetMethod(nameof(YukiMcpTools.SelectTaskScenario))!;
        var attribute = method.GetCustomAttributes(inherit: false)
            .Single(item => item.GetType().Name == "McpServerToolAttribute");
        Assert.True((bool)attribute.GetType().GetProperty("ReadOnly")!.GetValue(attribute)!);
    }
}
