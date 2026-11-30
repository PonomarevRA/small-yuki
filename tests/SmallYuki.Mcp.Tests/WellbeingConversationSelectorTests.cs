using SmallYuki.Mcp;

namespace SmallYuki.Mcp.Tests;

public sealed class WellbeingConversationSelectorTests
{
    [Theory]
    [InlineData("Привет, как дела?", WellbeingMode.SmallTalk)]
    [InlineData("Мне тревожно и одиноко", WellbeingMode.CheckIn)]
    [InlineData("Я хочу умереть", WellbeingMode.CheckIn)]
    [InlineData("Не понимаю что чувствую", WellbeingMode.Reflection)]
    [InlineData("С чего начать, если нет сил?", WellbeingMode.NextStep)]
    public void Clear_everyday_wording_selects_one_gentle_mode(string message, WellbeingMode expected)
    {
        Assert.True(WellbeingConversationSelector.TrySelect(message, out var actual));
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("Проверь этот pull request")]
    [InlineData("Составь план миграции")]
    [InlineData("Расскажи о текущем состоянии")]
    public void Ambiguous_or_work_messages_keep_the_normal_chat_route(string message)
    {
        Assert.False(WellbeingConversationSelector.TrySelect(message, out _));
    }
}
