using NtcsLogistics.Core;
using Xunit;

namespace NtcsLogistics.Tests;

public class StockTests
{
    [Fact]
    public void Deficits_list_only_items_below_target()
    {
        var norms = new StockNorms(new Dictionary<string, int> { ["tourniquet"] = 6, ["suture"] = 3, ["gypsum"] = 2 });
        var stock = Nt.StockOf(("tourniquet", 2), ("suture", 10));

        var deficits = norms.Deficits(stock);

        Assert.Equal(4, deficits["tourniquet"]);
        Assert.Equal(2, deficits["gypsum"]);
        Assert.False(deficits.ContainsKey("suture"));
    }

    [Fact]
    public void Take_never_goes_below_zero()
    {
        var stock = Nt.StockOf(("tourniquet", 2));

        Assert.Equal(2, stock.Take("tourniquet", 5));
        Assert.Equal(0, stock.Count("tourniquet"));
    }

    [Fact]
    public void Item_ids_ignore_letter_case()
    {
        var stock = Nt.StockOf(("Tourniquet", 1));

        Assert.Equal(1, stock.Count("tourniquet"));
    }
}
