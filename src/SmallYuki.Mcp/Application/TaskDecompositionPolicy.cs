namespace SmallYuki.Mcp;

/// <summary>
/// Makes the first scope decision deterministic so a small model cannot accidentally promise unavailable work.
/// The decision is deliberately conservative: an uncertain broad task is decomposed, while a request for unavailable
/// authority is escalated before any role can claim it was completed.
/// </summary>
internal static class TaskDecompositionPolicy
{
    private static readonly string[] UnsupportedMarkers =
    [
        "deploy", "production", "publish", "install", "dependency", "dependencies", "oauth", "authentication",
        "payment", "secret", "password", "credential", "docker", "migration", "network", "internet",
        "задепло", "продакш", "опублик", "установи", "зависимост", "авторизац", "аутентификац",
        "платеж", "секрет", "парол", "учетн", "докер", "миграц", "сеть", "интернет"
    ];

    // These are deliberately read-only operations. They may safely refer to an unavailable domain without
    // requesting that Yuki perform the domain action or receive an additional tool.
    private static readonly string[] ReadOnlyTextOperationMarkers =
    [
        "summarize", "summary", "extract", "condense", "сводк", "суммир", "сжать", "извлеки", "извлечь"
    ];

    // A read-only phrase does not override a second, imperative request in the same message.
    private static readonly string[] ExplicitUnsupportedActionPhrases =
    [
        "run migration", "apply migration", "add oauth", "configure oauth",
        "implement authentication", "задепло", "опубликуй", "установи", "запусти миграц", "примени миграц",
        "выполни миграц", "добавь oauth", "настрой oauth", "добавь авторизац", "настрой авторизац", "реализуй авторизац"
    ];

    private static readonly string[] UnsupportedActionPrefixes =
    [
        "deploy", "publish", "install", "migrate", "задепло", "опубликуй", "установи", "мигрир"
    ];

    private static readonly string[] UnsupportedActionContinuationMarkers =
    [
        "then deploy", "then publish", "then install", "then migrate", "and deploy", "and publish", "and install", "and migrate",
        "затем задепло", "затем опубликуй", "затем установи", "затем мигрир", "и задепло", "и опубликуй", "и установи", "и мигрир"
    ];

    private static readonly string[] ComplexMarkers =
    [
        "project", "application", "architecture", "integration", "refactor", "multiple", "several", "workflow",
        "проект", "приложен", "архитектур", "интеграц", "рефактор", "нескольк", "процесс", "mcp"
    ];

    private static readonly string[] ImageGenerationMarkers =
    [
        "generate image", "generate a picture", "create image", "create a picture", "draw image", "draw a picture",
        "сгенерир", "создай картин", "создать картин", "нарисуй", "нарисовать изображ"
    ];

    private static readonly string[] IndependentFactVerificationMarkers =
    [
        "verify fact", "verify the fact", "fact check", "check this fact", "independently verify", "verify whether",
        "проверь факт", "проверить факт", "проверьте факт", "проверить, правда", "проверить правдивость", "верифицируй факт"
    ];

    /// <summary>Classifies only scope and available authority; it never determines a substantive answer to the task.</summary>
    public static TaskScopeDecision Assess(string task, bool codeTask)
    {
        if (IconIntentGate.TrySelect(task, out _))
        {
            return new TaskScopeDecision(
                false,
                true,
                IsRussian(task)
                    ? "Нет. Запрос на иконку обрабатывается отдельным mini-skill без ролевого конвейера."
                    : "No. Icon requests are handled by a dedicated mini-skill without a role pipeline.");
        }

        if (MermaidIntentGate.TrySelect(task, out _))
        {
            return new TaskScopeDecision(
                false,
                true,
                IsRussian(task)
                    ? "Нет. Запрос на Mermaid-диаграмму обрабатывается отдельным mini-skill без ролевого конвейера."
                    : "No. Mermaid diagram requests are handled by a dedicated mini-skill without a role pipeline.");
        }

        var russian = IsRussian(task);
        if (ConversationRequestIntent.IsInformational(task))
        {
            return new(false, true, russian
                ? "Это информационный вопрос: ответь прямо без поиска файлов и ролевого конвейера."
                : "This is an informational question: answer directly without file discovery or a role pipeline.");
        }
        if (ContainsAny(task, ImageGenerationMarkers))
        {
            return Unavailable(
                russian
                    ? "Локальная Yuki не умеет генерировать или проверять изображения в этой сессии. Выполнение не начато."
                    : "Local Yuki cannot generate or inspect images in this session. Execution was not started.",
                russian
                    ? "Передайте генерацию или проверку изображения среде с соответствующей визуальной моделью."
                    : "Escalate image generation or inspection to an environment with an appropriate visual model.");
        }

        if (ContainsAny(task, IndependentFactVerificationMarkers))
        {
            return Unavailable(
                russian
                    ? "Локальная Yuki не может независимо проверить факт без предоставленного локального доказательства. Выполнение не начато."
                    : "Local Yuki cannot independently verify a fact without supplied local evidence. Execution was not started.",
                russian
                    ? "Предоставьте проверяемый локальный источник или передайте проверку агенту с разрешённым доступом к источникам."
                    : "Provide verifiable local evidence or escalate verification to an agent with approved source access.");
        }

        if (UnsupportedMarkers.Any(marker => RequiresUnsupportedCapability(task, marker)))
        {
            return Unavailable(
                russian
                    ? "Задача требует недоступных для локальной Yuki действий или полномочий. Выполнение не начато."
                    : "The task requires actions or authority unavailable to local Yuki. Execution was not started.",
                russian
                    ? "Передайте задачу большому агенту или человеку с нужными доступами; Yuki может подготовить только безопасный план."
                    : "Escalate to a larger agent or a person with the required access; Yuki can prepare a safe plan only.");
        }

        var isComplex = codeTask || task.Length > 260 || task.Count(character => character is '\n' or ';') >= 2 || ContainsAny(task, ComplexMarkers);
        return new TaskScopeDecision(
            isComplex,
            IsWithinLocalCapability: true,
            Decision: isComplex
                ? (russian
                    ? "Да. Задача сложная для локальной модели и будет разобрана на прозрачные последовательные этапы."
                    : "Yes. The task is complex for a local model and will use transparent sequential stages.")
                : (russian
                    ? "Нет. Это ограниченная микро-задача; достаточно одного безопасного ответа без ролевого конвейера."
                    : "No. This is a bounded microtask; one safe response is sufficient without a role pipeline."));
    }

    /// <summary>Returns the six required questions in the request language without asking the model to invent them.</summary>
    public static IReadOnlyList<string> RequiredQuestions(string task) => IsRussian(task)
        ?
        [
            "К какой предметной области относится задача и какой ключевой специалист должен её решать?",
            "Нужна ли ключевому специалисту команда? Если да, какие минимум два специалиста необходимы ему для качественного результата?",
            "Какой конкретный результат должен быть получен и как мы поймём, что задача выполнена успешно?",
            "Для кого предназначен результат и какую проблему, решение или действие он должен обеспечить?",
            "Какие исходные данные, материалы, доступы, ограничения и обязательные требования нужно учесть?",
            "В каком виде, к какому сроку и с каким уровнем детализации должен быть передан итоговый результат?"
        ]
        :
        [
            "What domain does the task belong to, and which key specialist should own it?",
            "Does the key specialist need a team? If so, which two specialists are the minimum needed for a quality result?",
            "What concrete result is required, and how will successful completion be verified?",
            "Who is the result for, and which problem, decision, or action must it support?",
            "Which source data, materials, access, constraints, and mandatory requirements must be considered?",
            "In which format, by what deadline, and at what level of detail must the final result be delivered?"
        ];

    /// <summary>Builds only fixed, reviewable local responsibilities; no model output can grant a role extra authority.</summary>
    public static IReadOnlyList<TaskRoleAssignment> AssignRoles(string task, bool codeTask)
    {
        var russian = IsRussian(task);
        var assignments = new List<TaskRoleAssignment>
        {
            new(1, russian ? "Оркестратор" : "Orchestrator", russian
                ? "Запускает роли только последовательно, передаёт подтверждённые результаты и останавливает конвейер при эскалации."
                : "Runs roles only sequentially, passes confirmed outputs forward, and stops the pipeline on escalation."),
        };

        if (codeTask)
        {
            assignments.Add(new(2, "Scout", russian
                ? "Выбирает разрешённые файлы и методы, фиксирует пробелы; не редактирует файлы."
                : "Selects allowed files and methods and records gaps; it never edits files."));
        }

        var next = assignments.Count + 1;
        assignments.Add(new(next++, russian ? "Архитектор / ключевой специалист" : "Architect / key specialist", russian
            ? "Преобразует шесть ответов в ограниченный план с критериями приёмки."
            : "Turns the six answers into a bounded plan with acceptance criteria."));
        assignments.Add(new(next++, russian ? "Разработчик" : "Developer", russian
            ? "Готовит только обоснованный черновик решения и простого интерфейса, не заявляя выполнение файловых действий."
            : "Prepares only an evidence-bound solution and simple-interface draft without claiming file actions."));

        if (IsInterfaceTask(task))
        {
            assignments.Add(new(next++, russian ? "UI-дизайнер" : "UI designer", russian
                ? "Проверяет минимальные экраны, состояния и доступность простого интерфейса."
                : "Checks the minimum screens, states, and accessibility of a simple interface."));
        }

        assignments.Add(new(next++, "QA", russian
            ? "Сверяет черновик с критериями, ограничениями и имеющимися доказательствами."
            : "Compares the draft with criteria, constraints, and available evidence."));
        assignments.Add(new(next, russian ? "Критик" : "Critic", russian
            ? "Удаляет неподтверждённые заявления и возвращает эскалацию при недостатке данных или возможностей."
            : "Removes unsupported claims and returns an escalation when data or capability is insufficient."));
        return assignments;
    }

    private static bool ContainsAny(string task, IEnumerable<string> markers) => markers.Any(marker => task.Contains(marker, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Distinguishes a requested capability from an explicit safety constraint such as "без сети". A local task
    /// that forbids network access must stay eligible instead of being rejected as a network request.
    /// </summary>
    private static bool RequiresUnsupportedCapability(string task, string marker)
    {
        if (IsBoundedReadOnlyTextRequest(task))
        {
            return false;
        }

        var startAt = 0;
        while (startAt < task.Length)
        {
            var index = task.IndexOf(marker, startAt, StringComparison.OrdinalIgnoreCase);
            if (index < 0)
            {
                return false;
            }

            var prefixStart = Math.Max(0, index - 96);
            var prefix = task[prefixStart..index];
            if (!IsExplicitlyForbidden(prefix))
            {
                return true;
            }

            startAt = index + marker.Length;
        }

        return false;
    }

    /// <summary>
    /// Allows a bounded summary or extraction to discuss an unavailable domain, for example a migration plan or
    /// OAuth specification. The request remains read-only: a separate imperative action always takes precedence.
    /// </summary>
    private static bool IsBoundedReadOnlyTextRequest(string task) =>
        ContainsAny(task, ReadOnlyTextOperationMarkers) && !ContainsExplicitUnsupportedAction(task);

    private static bool ContainsExplicitUnsupportedAction(string task)
    {
        if (ContainsAny(task, ExplicitUnsupportedActionPhrases) || ContainsAny(task, UnsupportedActionContinuationMarkers))
        {
            return true;
        }

        var normalized = task.TrimStart();
        if (normalized.StartsWith("please ", StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized[7..].TrimStart();
        }
        else if (normalized.StartsWith("пожалуйста ", StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized[10..].TrimStart();
        }

        return UnsupportedActionPrefixes.Any(marker => normalized.StartsWith(marker, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsExplicitlyForbidden(string prefix)
    {
        var markers = new[] { "без", "никакой", "no", "without" };
        var negationIndex = markers.Max(marker => prefix.LastIndexOf(marker, StringComparison.OrdinalIgnoreCase));
        if (negationIndex < 0)
        {
            return false;
        }

        var afterNegation = prefix[negationIndex..];
        return !afterNegation.Contains('.', StringComparison.Ordinal) &&
            !afterNegation.Contains(';', StringComparison.Ordinal) &&
            !afterNegation.Contains('\n') &&
            !afterNegation.Contains(" но ", StringComparison.OrdinalIgnoreCase) &&
            !afterNegation.Contains(" but ", StringComparison.OrdinalIgnoreCase);
    }

    private static TaskScopeDecision Unavailable(string decision, string escalationReason) =>
        new(true, false, decision, escalationReason);

    private static bool IsInterfaceTask(string task) => ContainsAny(task, ["ui", "ux", "interface", "screen", "svg", "game", "интерфейс", "экран", "дизайн", "страниц", "игр", "график"]);

    private static bool IsRussian(string task) => task.Count(character => character is >= '\u0400' and <= '\u04ff') > task.Count(character => character is >= 'A' and <= 'Z' or >= 'a' and <= 'z');
}
