using System.Globalization;
using System.Text;

namespace TubeMes.Eval;

public static class Report
{
    public static string Build(List<RunResult> results, QuestionSuite suite, Dictionary<string, ExpectedAnswer> expected, EvalOptions opt, Pricing pricing)
    {
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        var n = results.Count;
        var lat = results.Select(r => r.LatencyMs / 1000.0).OrderBy(x => x).ToList();
        double P(double q) => lat.Count == 0 ? 0 : lat[(int)Math.Min(lat.Count - 1, Math.Ceiling(q * lat.Count) - 1)];
        var costs = results.Where(r => r.Cost is not null).Select(r => r.Cost!.Value).ToList();
        var costKnown = costs.Count == n;

        sb.AppendLine($"# Evaluation results");
        sb.AppendLine();
        sb.AppendLine($"- Run at (UTC): {DateTime.UtcNow:yyyy-MM-dd HH:mm}");
        sb.AppendLine($"- Model: `{opt.Model}`, effort `{opt.Effort}`, {suite.Questions.Count} questions x {opt.Runs} runs = {n} runs");
        sb.AppendLine($"- Prices: {pricing.Source}");
        sb.AppendLine();
        sb.AppendLine("| Metric | Value |");
        sb.AppendLine("|---|---|");
        sb.AppendLine($"| Answer accuracy | {results.Count(r => r.Grade.Correct)}/{n} ({100.0 * results.Count(r => r.Grade.Correct) / Math.Max(1, n):0.0}%) |");
        sb.AppendLine($"| Correct tool choice | {results.Count(r => r.Grade.ToolsOk)}/{n} ({100.0 * results.Count(r => r.Grade.ToolsOk) / Math.Max(1, n):0.0}%) |");
        sb.AppendLine($"| Latency p50 / p95 (s) | {P(0.5).ToString("0.0", inv)} / {P(0.95).ToString("0.0", inv)} |");
        sb.AppendLine($"| Tool calls per question (mean) | {results.Average(r => (double)r.ToolCalls.Count).ToString("0.0", inv)} |");
        sb.AppendLine(costKnown
            ? $"| Cost per question (mean) / total | ${costs.Average().ToString("0.0000", inv)} / ${costs.Sum().ToString("0.00", inv)} |"
            : "| Cost | unknown: a price for this model or token type is missing in pricing.json |");
        sb.AppendLine($"| Errors / refusals | {results.Count(r => r.Error is not null)} / {results.Count(r => r.StopReason == "refusal")} |");
        sb.AppendLine();
        sb.AppendLine("| Q | Question | Expected (from SQL) | Correct | Tools OK | Mean latency (s) | Notes |");
        sb.AppendLine("|---|---|---|---|---|---|---|");
        foreach (var q in suite.Questions)
        {
            var rs = results.Where(r => r.QuestionId == q.Id).ToList();
            if (rs.Count == 0) continue;
            var notes = string.Join(" / ", rs.Select(r => r.Error ?? r.Grade.Why).Where(s => !string.IsNullOrEmpty(s)).Distinct());
            sb.AppendLine($"| {q.Id} | {q.Text.Replace("|", "/")} | {expected[q.Id].Display} | {rs.Count(r => r.Grade.Correct)}/{rs.Count} | {rs.Count(r => r.Grade.ToolsOk)}/{rs.Count} | {rs.Average(r => r.LatencyMs / 1000.0).ToString("0.0", inv)} | {notes.Replace("|", "/")} |");
        }
        return sb.ToString();
    }
}
