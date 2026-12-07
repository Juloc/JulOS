using System.Text.Json;
using JulOS.Tools;

namespace JulOS.Tests.Tools;

/// <summary>The fingerprint of the arguments is the one the app computes (RFC 8785): a stopgap copy of the base's, so it is kept to the RFC's own examples and to the refusals of decision 352.</summary>
public class ToolArgumentsTests
{
    private static string Canon(string json) { using var d = JsonDocument.Parse(json); return ToolArguments.Canonical(d.RootElement); }

    [Fact]
    public void The_example_of_the_RFC_comes_out_as_written_there()
    {
        const string input = """{"numbers":[333333333.33333329,1E30,4.50,2e-3,0.000000000000000000000000001],"string":"\u20ac$\u000F\u000aA'\u0042\u0022\u005c\\\"/","literals":[null,true,false]}""";
        Assert.Equal("""{"literals":[null,true,false],"numbers":[333333333.3333333,1e+30,4.5,0.002,1e-27],"string":"€$\u000f\nA'B\"\\\\\"/"}""", Canon(input));
    }

    [Fact]
    public void Names_are_sorted_as_UTF_16_code_units_and_white_space_goes()
    {
        Assert.Equal("{\"\\r\":1,\"1\":2,\"\u0080\":3,\"ö\":4,\"€\":5,\"\U0001F600\":6,\"\ufb33\":7}", Canon("{ \"\\ufb33\":7, \"\\ud83d\\ude00\":6, \"\\u20ac\":5, \"\\u00f6\":4, \"\\u0080\":3, \"1\":2, \"\\r\":1 }"));
        Assert.Equal("{\"a\":[1,{\"b\":2}]}", Canon("{\n  \"a\" : [ 1 , { \"b\" : 2 } ]\n}"));
        Assert.Equal(ToolArguments.Fingerprint("{\"b\":1,\"a\":2}"), ToolArguments.Fingerprint("{\"a\":2,\"b\":1}"));
        Assert.NotEqual(ToolArguments.Fingerprint("{\"a\":1}"), ToolArguments.Fingerprint("{\"a\":\"1\"}"));
        Assert.Equal(43, ToolArguments.Fingerprint("{}").Length);
        Assert.Matches("^[A-Za-z0-9_-]{43}$", ToolArguments.Fingerprint("{\"a\":1}"));
    }

    [Fact]
    public void Numbers_are_written_as_ECMAScript_writes_them()
    {
        Assert.Equal("[0,1,-1,0.5,100,1e+21,1e-7,123456789012]", Canon("[-0, 1.0, -1, 0.50, 1e2, 1E21, 1e-7, 123456789012]"));
    }

    [Fact]
    public void Arguments_that_cannot_be_told_apart_are_refused()
    {
        string? Refusal(string json) { using var d = JsonDocument.Parse(json); return ToolArguments.Refusal(d.RootElement); }
        Assert.Null(Refusal("{\"a\":9007199254740992,\"b\":0.1,\"c\":[1,2]}"));
        Assert.NotNull(Refusal("{\"a\":9007199254740993}"));
        Assert.NotNull(Refusal("{\"a\":1,\"a\":2}"));
        Assert.NotNull(Refusal("{\"a\":1,\"A\":2}"));
        Assert.NotNull(Refusal("{\"x\":{\"a\":1,\"A\":2}}"));
        Assert.NotNull(Refusal("{\"a\":0.1234567890123456789}"));
    }
}
