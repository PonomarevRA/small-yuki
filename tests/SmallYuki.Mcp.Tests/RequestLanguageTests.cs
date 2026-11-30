using SmallYuki.Mcp;

namespace SmallYuki.Mcp.Tests;

public sealed class RequestLanguageTests
{
    [Fact]
    public void Cyrillic_request_requests_a_russian_response()
    {
        var instruction = RequestLanguage.ResponseInstruction("Проверь настройки модели");

        Assert.Contains("Russian", instruction, StringComparison.Ordinal);
    }

    [Fact]
    public void Latin_request_requests_an_english_response()
    {
        var instruction = RequestLanguage.ResponseInstruction("Check the model configuration");

        Assert.Contains("English", instruction, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("найди информацию про historic-portfolio. в code-atlas", "Russian")]
    [InlineData("find information about historic-portfolio in code-atlas", "English")]
    [InlineData("Explain the Russian word привет", "English")]
    public void Technical_identifiers_do_not_override_the_language_of_the_instruction(string request, string expected)
    {
        Assert.Contains(expected, RequestLanguage.ResponseInstruction(request), StringComparison.Ordinal);
    }
}
