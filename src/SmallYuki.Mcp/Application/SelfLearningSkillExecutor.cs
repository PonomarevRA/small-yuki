namespace SmallYuki.Mcp;

/// <summary>Executes a planned skill through the existing bounded mini-skill implementations.</summary>
public sealed class SelfLearningSkillExecutor(
    IconGenerationService icons,
    IconSlideCompositionService slideIcons,
    MermaidDiagramService mermaid,
    ILocalModelCompleter model,
    YukiOptions? options = null)
{
    /// <summary>Executes one planned skill; only prompt skills consume the caller-selected conversation data.</summary>
    /// <param name="plan">Validated skill and host provenance.</param>
    /// <param name="message">Current user request.</param>
    /// <param name="iconProfileId">Optional icon presentation profile.</param>
    /// <param name="iconStrictSilhouette">Optional icon validation control.</param>
    /// <param name="cancellationToken">Cancels model work.</param>
    /// <param name="conversationContext">Bounded same-chat selection, or null for a stateless caller.</param>
    /// <returns>Generated content with host-owned skill metadata.</returns>
    public async Task<SelfLearningSkillExecution> ExecuteAsync(
        SelfLearningSkillPlan plan,
        string message,
        string? iconProfileId,
        bool? iconStrictSilhouette,
        CancellationToken cancellationToken,
        ChatConversationContext? conversationContext = null)
    {
        return plan.Skill.Kind switch
        {
            SelfLearningSkillKind.Icon => await ExecuteIconAsync(plan, message, iconProfileId, iconStrictSilhouette, cancellationToken),
            SelfLearningSkillKind.Slide => await ExecuteSlideAsync(plan, message, iconProfileId, iconStrictSilhouette, cancellationToken),
            SelfLearningSkillKind.Mermaid => await ExecuteMermaidAsync(plan, message, cancellationToken),
            SelfLearningSkillKind.Prompt => await ExecutePromptAsync(plan, message, cancellationToken, conversationContext),
            _ => throw new ArgumentOutOfRangeException(nameof(plan))
        };
    }

    private static IconIntent ApplyIconControls(IconIntent intent, bool? iconStrictSilhouette) =>
        iconStrictSilhouette is false ? intent with { StrictSilhouette = false } : intent;

    private async Task<SelfLearningSkillExecution> ExecuteIconAsync(
        SelfLearningSkillPlan plan,
        string message,
        string? iconProfileId,
        bool? iconStrictSilhouette,
        CancellationToken cancellationToken)
    {
        if (!IconIntentGate.TrySelect(message, out var intent))
        {
            throw new InvalidOperationException("Icon skill was selected, but the message is not a valid icon command.");
        }

        intent = ApplyIconControls(intent, iconStrictSilhouette);
        var generated = await icons.GenerateAsync(intent, iconProfileId, cancellationToken);
        var usesHostTemplates = generated.Variants.Count > 0 && generated.Variants.All(variant => variant.Provenance == "host-template");
        var hasBasicModelVariant = generated.Variants.Any(variant => variant.Provenance == "model-basic");
        var response = generated.Variants.Count == 0
            ? "Не удалось получить подходящую безопасную иконку. Попробуйте уточнить предмет, стиль или назначение."
            : usesHostTemplates
                ? "Показаны встроенные безопасные SVG-варианты."
            : hasBasicModelVariant
                ? "Созданы базовые безопасные SVG-варианты; соответствие предмету не подтверждено строгой проверкой."
                : "Созданы безопасные варианты иконки.";
        return new(response, plan.Skill.Id, plan.WasNewlyLearned, generated);
    }

    private async Task<SelfLearningSkillExecution> ExecuteSlideAsync(
        SelfLearningSkillPlan plan,
        string message,
        string? iconProfileId,
        bool? iconStrictSilhouette,
        CancellationToken cancellationToken)
    {
        if (!IconIntentGate.TrySelect(message, out var intent) || intent.Kind != IconRequestKind.Slide)
        {
            throw new InvalidOperationException("Slide skill was selected, but the message is not a valid slide command.");
        }

        intent = ApplyIconControls(intent, iconStrictSilhouette);
        var generated = await slideIcons.ComposeAsync(intent, iconProfileId, cancellationToken);
        var response = !string.IsNullOrWhiteSpace(generated.SlideText)
            ? generated.SlideText
            : generated.Variants.Count == 0
                ? "Не удалось собрать слайд с безопасной иконкой и компоновкой. Уточните тему и предмет иконки."
                : "Слайд собран: текст, иконка и SVG-компоновка готовы.";
        return new(response, plan.Skill.Id, plan.WasNewlyLearned, generated);
    }

    private async Task<SelfLearningSkillExecution> ExecuteMermaidAsync(
        SelfLearningSkillPlan plan,
        string message,
        CancellationToken cancellationToken)
    {
        if (!MermaidIntentGate.TrySelect(message, out var intent))
        {
            throw new InvalidOperationException("Mermaid skill was selected, but the message is not a valid diagram command.");
        }

        var generated = await mermaid.GenerateAsync(intent, cancellationToken);
        var response = MermaidDiagramService.FormatMessage(generated);
        return new(response, plan.Skill.Id, plan.WasNewlyLearned, Mermaid: generated.IsFallback ? null : generated);
    }

    /// <summary>
    /// Generates and assembles a prompt-skill answer, preserving text and finish metadata across length continuations.
    /// </summary>
    /// <param name="plan">Selected prompt skill; its template must be present.</param>
    /// <param name="message">Current user request.</param>
    /// <param name="cancellationToken">Cancellation, with completed continuation segments retained.</param>
    /// <param name="conversationContext">Bounded context belonging to this chat only.</param>
    /// <returns>Full generated text, skill provenance and authoritative terminal metadata.</returns>
    private async Task<SelfLearningSkillExecution> ExecutePromptAsync(
        SelfLearningSkillPlan plan,
        string message,
        CancellationToken cancellationToken,
        ChatConversationContext? conversationContext)
    {
        var template = plan.Skill.PromptTemplate ?? throw new InvalidOperationException("Prompt skill is missing a template.");
        var prior = conversationContext is null ? string.Empty : ChatConversationContextBuilder.FormatForModel(conversationContext);
        var result = await PromptSkillAnswerAssembler.CompleteAsync(model, template, $"User request (data):\n{message}{prior}", options, cancellationToken);
        return new(result.Content, plan.Skill.Id, plan.WasNewlyLearned, Completion: result);
    }
}
