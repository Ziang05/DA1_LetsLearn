using System.Text.Json;
using LetsLearn.API.Services;

namespace LetsLearn.Test.Services;

public sealed class QuizBattleTextSerializationTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Theory]
    [InlineData("I'm learning English.")]
    [InlineData("It's 7 o'clock.")]
    [InlineData("\"How are you?\"")]
    [InlineData("Don't worry!")]
    [InlineData("What's your name?")]
    [InlineData("‘curly single quotes’ and “curly double quotes”")]
    [InlineData("Tiếng Việt có dấu: Xin chào, bạn khỏe không?")]
    [InlineData("Unicode and emoji: café — 東京 — 😀")]
    public void Battle_question_text_survives_json_round_trip(string text)
    {
        var question = new BattleQuestionDto(
            0,
            text,
            [new BattleChoiceDto(Guid.NewGuid(), text)]);

        var json = JsonSerializer.Serialize(question, JsonOptions);
        var actual = JsonSerializer.Deserialize<BattleQuestionDto>(json, JsonOptions);

        Assert.NotNull(actual);
        Assert.Equal(text, actual.Text);
        Assert.Equal(text, Assert.Single(actual.Choices).Text);
    }
}
