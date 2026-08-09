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
}
