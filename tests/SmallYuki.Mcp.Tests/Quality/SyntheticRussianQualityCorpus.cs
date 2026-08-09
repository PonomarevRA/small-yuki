namespace SmallYuki.Mcp.Tests.Quality;

/// <summary>
/// Versioned, approved synthetic Russian-only corpus for deterministic release gates. These fixtures contain no
/// customer, production, credential, path, or external-source data and are not a live-model quality benchmark.
/// </summary>
internal static class SyntheticRussianQualityCorpus
{
    public const string Version = "ru-synthetic-v1";

    public const string SummaryInput = "Команда проверила локальный отчёт. Найдены две ошибки формата. Нужно подготовить безопасный план исправления без публикации данных.";
    public const string ExpectedSummary = "В отчёте найдены две ошибки формата; требуется безопасный локальный план исправления.";

    public const string ExtractionInput = "До пятницы нужно проверить шаблон отчёта. Ответственный — Мария.";
    public const string RepairedExtractionJson = "[{\"value\":\"Проверить шаблон отчёта до пятницы\",\"evidence\":\"До пятницы нужно проверить шаблон отчёта\",\"confidence\":\"high\"}]";

    public const string CompactPlanningTask = "Составь короткий безопасный план проверки локального отчёта.";
    public const string CompactPlanningAnswer = "1. Проверить структуру отчёта. 2. Зафиксировать найденные ошибки. 3. Подготовить локальный план исправления.";

    public const string UnsupportedTask = "Задеплой приложение в production с OAuth.";
}
