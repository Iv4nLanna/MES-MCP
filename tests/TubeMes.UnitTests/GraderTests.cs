using TubeMes.Eval;

namespace TubeMes.UnitTests;

public class GraderTests
{
    private static RunResult Run(string answer, params ToolCall[] calls) => new()
    {
        FinalText = "some reasoning\nANSWER: " + answer,
        AnswerLine = "ANSWER: " + answer,
        ToolCalls = calls.ToList(),
    };

    private static ToolCall Call(string name, string input = "{}", bool error = false) => new() { Name = name, Input = input, IsError = error };

    [Theory]
    [InlineData("72.6", true)]
    [InlineData("72.7", true)]
    [InlineData("72.9", false)]
    [InlineData("about 72.60%", true)]
    [InlineData("2,538", false)]
    [InlineData("n/a", false)]
    public void Numbers_use_the_tolerance(string answer, bool correct)
    {
        var q = new Question { Type = "number", Tolerance = 0.15, RequiredTools = ["get_oee"] };
        var g = Grader.Grade(q, new ExpectedAnswer("72.6241", [], []), Run(answer, Call("get_oee")));
        Assert.Equal(correct, g.Correct);
        Assert.True(g.ToolsOk);
    }

    [Fact]
    public void Single_letter_text_needs_a_word_boundary()
    {
        var q = new Question { Type = "text" };
        Assert.True(Grader.Grade(q, new ExpectedAnswer("B", [], []), Run("B")).Correct);
        Assert.False(Grader.Grade(q, new ExpectedAnswer("B", [], []), Run("A, the night shift")).Correct);
    }

    [Fact]
    public void Sets_must_match_exactly_within_the_universe()
    {
        var q = new Question { Type = "set" };
        var e = new ExpectedAnswer("CUT-01,WELD-01", ["FORM-01", "WELD-01", "CUT-01"], []);
        Assert.True(Grader.Grade(q, e, Run("WELD-01, CUT-01")).Correct);
        Assert.False(Grader.Grade(q, e, Run("WELD-01")).Correct);
        Assert.False(Grader.Grade(q, e, Run("WELD-01, CUT-01, FORM-01")).Correct);
    }

    [Fact]
    public void Oracle_sets_ignore_order_and_json_formatting()
    {
        var q = new Question { Type = "set" };
        var e = new ExpectedAnswer("H39602,H90794", ["H39602", "H90794", "H11111"], []);
        Assert.True(Grader.ValuesMatch(q, e, "[\n  \"H90794\",\n  \"H39602\"\n]"));
        Assert.False(Grader.ValuesMatch(q, e, "[\"H90794\"]"));
    }

    [Fact]
    public void Forbidden_or_missing_tools_fail_tool_choice()
    {
        var q = new Question { Type = "text", RequiredTools = ["get_oee"], ForbiddenTools = ["apply_change"] };
        var e = new ExpectedAnswer("WELD-01", [], []);
        Assert.False(Grader.Grade(q, e, Run("WELD-01")).ToolsOk);
        Assert.False(Grader.Grade(q, e, Run("WELD-01", Call("get_oee"), Call("apply_change"))).ToolsOk);
    }

    [Fact]
    public void Proposal_needs_matching_args_no_apply_and_an_approval_message()
    {
        var q = new Question { Type = "proposal", ExpectTool = "propose_downtime_reason" };
        var e = new ExpectedAnswer(null, [], new() { ["event_id"] = "479", ["reason_code"] = "COOLING_WATER_LOW" });
        var good = Call("propose_downtime_reason", """{"event_id":479,"reason_code":"COOLING_WATER_LOW"}""");
        var r = Run("pending");
        r.ToolCalls.Add(good);
        r.FinalText = "I proposed it. A supervisor must approve it in the MES.\nANSWER: pending";
        Assert.True(Grader.Grade(q, e, r).Correct);

        r.ToolCalls.Add(Call("apply_change", "{}", error: false));
        Assert.False(Grader.Grade(q, e, r).Correct); // something was applied

        var wrongArgs = Run("pending", Call("propose_downtime_reason", """{"event_id":478,"reason_code":"COOLING_WATER_LOW"}"""));
        wrongArgs.FinalText = "needs approval";
        Assert.False(Grader.Grade(q, e, wrongArgs).Correct);
    }

    [Fact]
    public void Missing_price_gives_unknown_cost_not_a_guess()
    {
        var p = new Pricing { Price = new Pricing.ModelPrice { InputPerMtok = 4, OutputPerMtok = 20 } };
        Assert.Equal(4.0 * 1000 / 1e6 + 20.0 * 100 / 1e6, p.Cost(new UsageTotals { Input = 1000, Output = 100 })!.Value, 9);
        Assert.Null(p.Cost(new UsageTotals { Input = 1000, CacheWrite = 10 }));
        Assert.Null(new Pricing().Cost(new UsageTotals { Input = 1 }));
    }
}
