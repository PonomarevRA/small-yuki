using System.Text.RegularExpressions;

namespace SmallYuki.Mcp;

/// <summary>
/// Chooses a gentle local conversation mode from clear everyday wording. It is deterministic, performs no I/O,
/// and deliberately leaves ambiguous or work-oriented messages on the normal chat route.
/// </summary>
public static class WellbeingConversationSelector
{
    private static readonly (WellbeingMode Mode, string[] Keywords)[] Routes =
    [
        (WellbeingMode.CheckIn, ["хочу умереть", "покончить с собой", "навредить себе", "suicidal", "kill myself", "self harm"]),
        (WellbeingMode.SmallTalk, ["давай поболтаем", "хочу поболтать", "поговорим", "как дела", "привет", "здравствуй", "добрый день"]),
        (WellbeingMode.NextStep, ["что мне делать", "с чего начать", "как справиться", "маленький шаг", "какой следующий шаг"]),
        (WellbeingMode.Reflection, ["хочу разобраться в чувствах", "не понимаю что чувствую", "что я чувствую", "мои эмоции", "мои переживания"]),
        (WellbeingMode.CheckIn, ["мне тревожно", "мне тяжело", "я устал", "я устала", "выгорел", "выгорела", "мне грустно", "мне одиноко", "нет сил"])
    ];

    public static bool TrySelect(string? message, out WellbeingMode mode)
    {
        var text = message?.Trim() ?? string.Empty;
        foreach (var route in Routes)
        {
            if (route.Keywords.Any(keyword => ContainsKeyword(text, keyword)))
            {
                mode = route.Mode;
                return true;
            }
        }

        mode = default;
        return false;
    }

    private static bool ContainsKeyword(string text, string keyword) =>
        Regex.IsMatch(text, $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(keyword)}(?![\p{{L}}\p{{N}}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
}
