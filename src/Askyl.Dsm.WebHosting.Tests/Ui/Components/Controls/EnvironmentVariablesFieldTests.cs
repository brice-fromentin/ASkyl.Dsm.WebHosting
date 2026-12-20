using Askyl.Dsm.WebHosting.Ui.Components.Controls;

namespace Askyl.Dsm.WebHosting.Tests.Ui.Components.Controls;

public class EnvironmentVariablesFieldTests
{
    [Fact]
    public void Parse_ReadsOneVariablePerLine_InTheirOrder_SkippingBlankLines()
    {
        var variables = EnvironmentVariablesField.Parse("ZETA=1\n\n   \nALPHA=2\r\nCONNECTION=Server=db;User=app\n");

        Assert.Equal([new("ZETA", "1"), new("ALPHA", "2"), new("CONNECTION", "Server=db;User=app")], variables.ToList());
    }

    [Theory]
    [InlineData(" NAME = spaced value ", "NAME", " spaced value ")]
    [InlineData("FLAG", "FLAG", "")]
    [InlineData("EMPTY=", "EMPTY", "")]
    public void Parse_TrimsTheName_AndKeepsTheValueAsTyped(string line, string name, string value)
    {
        Assert.Equal([new(name, value)], EnvironmentVariablesField.Parse(line).ToList());
    }

    [Fact]
    public void Parse_ALaterLineNamingTheSameVariable_Wins()
    {
        Assert.Equal([new("NAME", "second")], EnvironmentVariablesField.Parse("NAME=first\nNAME=second").ToList());
    }

    [Fact]
    public void Format_ThenParse_KeepsOrderAndValues()
    {
        var variables = new Dictionary<string, string> { ["ZETA"] = String.Empty, ["ALPHA"] = "a=b c", ["MIDDLE"] = " m " };
        // A list, so the comparison holds the order: two dictionaries compare as sets
        List<KeyValuePair<string, string>> expected = [.. variables];

        var text = EnvironmentVariablesField.Format(variables);

        Assert.Equal("ZETA=\nALPHA=a=b c\nMIDDLE= m ", text);
        Assert.Equal(expected, [.. EnvironmentVariablesField.Parse(text)]);
    }
}
