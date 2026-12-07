using HolyOrder.Core.Speech;

namespace HolyOrder.Core.Tests;

public class AnswerParserTests
{
    [Theory]
    [InlineData("yes")]
    [InlineData("Aye.")]
    [InlineData("Yes, my lord")]
    [InlineData("Very well, I will pay.")]
    [InlineData("*nods* yeah")]
    [InlineData("I swear it")]
    [InlineData("of course")]
    [InlineData("OK")]
    public void ReadsYes(string line) => Assert.Equal(Answer.Yes, AnswerParser.Parse(line));

    [Theory]
    [InlineData("no")]
    [InlineData("Nay!")]
    [InlineData("I will not.")]
    [InlineData("I won't pay you a thing")]
    [InlineData("never")]
    [InlineData("Of course not")]
    [InlineData("go to hell, knight")]
    [InlineData("*shakes head* nope")]
    public void ReadsNo(string line) => Assert.Equal(Answer.No, AnswerParser.Parse(line));

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("Who are you?")]
    [InlineData("yes?")]
    [InlineData("yes and no")]
    [InlineData("I am a traveller from the east")]
    [InlineData("*waves*")]
    public void UnclearOtherwise(string? line) => Assert.Equal(Answer.Unclear, AnswerParser.Parse(line));
}
