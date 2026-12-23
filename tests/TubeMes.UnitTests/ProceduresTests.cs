using TubeMes.Api;

namespace TubeMes.UnitTests;

public class ProceduresTests
{
    [Fact]
    public void All_sops_parse_into_numbered_sections_with_text()
    {
        var sections = Procedures.Load();
        Assert.Equal(7, sections.Select(s => s.SopId).Distinct().Count());
        Assert.All(sections, s =>
        {
            Assert.Matches(@"^SOP-\d{2}$", s.SopId);
            Assert.False(string.IsNullOrWhiteSpace(s.Heading));
            Assert.True(s.Text.Length > 40, s.Ref);
        });
        Assert.Contains(sections, s => s.Ref == "SOP-02 §3" && s.Heading == "Replace the impeder");
        // Section numbers run 1..n in every SOP.
        foreach (var g in sections.GroupBy(s => s.SopId))
            Assert.Equal(Enumerable.Range(1, g.Count()), g.Select(s => s.Section));
    }
}
