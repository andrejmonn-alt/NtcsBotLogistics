using NtcsLogistics.Core;
using Xunit;

namespace NtcsLogistics.Tests;

public class StockReportTests
{
    [Fact]
    public void Most_missing_items_come_first()
    {
        var norms = new StockNorms(new Dictionary<string, int> { ["tourniquet"] = 6, ["suture"] = 16, ["gypsum"] = 4 });
        var stock = Nt.StockOf(("tourniquet", 5), ("suture", 20));

        var lines = StockReport.Build(norms, stock);

        Assert.Equal(["gypsum", "tourniquet", "suture"], lines.Select(l => l.ItemId));
        Assert.Equal(4, lines[0].Missing);
        Assert.Equal(0, lines[2].Missing);
    }

    [Fact]
    public void Format_shows_shortage_or_ok()
    {
        Assert.Equal("Жгут 2/6 (-4)", StockReport.Format(new StockLine("tourniquet", 2, 6), "Жгут"));
        Assert.Equal("Швы 20/16 ok", StockReport.Format(new StockLine("suture", 20, 16), "Швы"));
    }

    [Fact]
    public void Default_norms_cover_the_basics()
    {
        foreach (var id in new[] { "tourniquet", "antibleeding1", "suture", "gypsum", "antidama1", "antibloodloss2" })
            Assert.True(MedicalNorms.Default.Targets.ContainsKey(id), id);
    }
}
