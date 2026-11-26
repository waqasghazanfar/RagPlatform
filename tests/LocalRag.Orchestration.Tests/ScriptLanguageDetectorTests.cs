using LocalRag.Shared;
using Xunit;

namespace LocalRag.Orchestration.Tests;

public sealed class ScriptLanguageDetectorTests
{
    [Theory]
    [InlineData("When was Acme founded?", "en")]
    [InlineData("قراقرم لائبریری کس دن بند رہتی ہے؟", "ur")]
    [InlineData("متى يُقام مهرجان الصقور في واحة الريم؟", "ar")]
    [InlineData("Order 123 کی حیثیت کیا ہے؟", "ur")]
    [InlineData("What does مستشفى mean?", "en")]
    [InlineData("مهرجان الصقور یقام عادةً في شهر مارس", "ar")]
    public void Detect_ReturnsMajorityScriptLanguage(string text, string expected)
    {
        Assert.Equal(expected, ScriptLanguageDetector.Detect(text));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("123 - 456 ?")]
    public void Detect_ReturnsNull_WhenTextHasNoLetters(string? text)
    {
        Assert.Null(ScriptLanguageDetector.Detect(text));
    }
}
