using NtcsLogistics.Core;
using Xunit;

namespace NtcsLogistics.Tests;

public class FinesTests
{
    [Fact]
    public void Drunk_patient_pays_half_rounded_up()
    {
        var fines = Fines.Compute(new Dictionary<string, int> { ["Ivan"] = 101 }, new HashSet<string> { "Ivan" }, new Dictionary<string, string>());

        Assert.Equal(new Fine("Ivan", "Ivan", 51, FineReason.Drunk), Assert.Single(fines));
    }

    [Fact]
    public void Drunk_victim_and_attacker_both_pay()
    {
        var fines = Fines.Compute(new Dictionary<string, int> { ["Ivan"] = 80 }, new HashSet<string> { "Ivan" },
            new Dictionary<string, string> { ["Ivan"] = "Petr" });

        Assert.Equal(2, fines.Count);
        Assert.Contains(new Fine("Petr", "Ivan", 80, FineReason.Assault), fines);
        Assert.Contains(new Fine("Ivan", "Ivan", 40, FineReason.Drunk), fines);
    }

    [Fact]
    public void Sober_and_unharmed_pay_nothing()
    {
        Assert.Empty(Fines.Compute(new Dictionary<string, int> { ["Ivan"] = 300 }, new HashSet<string>(), new Dictionary<string, string>()));
    }

    [Fact]
    public void Takes_everything_when_the_wallet_is_short()
    {
        Assert.Equal(30, Fines.Collectable(51, 30));
        Assert.Equal(51, Fines.Collectable(51, 500));
    }

    [Fact]
    public void Outpost_steps_come_in_order()
    {
        Assert.Equal(new[] { OutpostSchedule.Step.Fines }, OutpostSchedule.Due(0, 20));
        Assert.Equal(new[] { OutpostSchedule.Step.Sell, OutpostSchedule.Step.PayDonors }, OutpostSchedule.Due(20, 80));
        Assert.Equal(new[] { OutpostSchedule.Step.Buy, OutpostSchedule.Step.DrawBlood }, OutpostSchedule.Due(80, 200));
        Assert.Equal(5, OutpostSchedule.Due(0, 30, speed: 5).Count()); // test mode: 5× faster
    }

    [Fact]
    public void Death_fines_depend_on_the_cause()
    {
        Assert.Equal(150, DeathFines.Classify("Affliction", "cardiacarrest").Fine);
        Assert.Equal(100, DeathFines.Classify("Affliction", "bloodloss").Fine);
        Assert.Equal(75, DeathFines.Classify("Affliction", "gunshotwound").Fine);
        Assert.Equal(50, DeathFines.Classify("Pressure", null).Fine);
        Assert.Equal(50, DeathFines.Classify("Affliction", "barotrauma").Fine);
        Assert.Equal(0, DeathFines.Classify("Disconnected", null).Fine);
        Assert.Equal(100, DeathFines.Classify("Affliction", "something_new").Fine);
        Assert.Equal(75, DeathFines.Each(150, 2));
    }

    [Fact]
    public void Premium_is_shared_by_the_savers()
    {
        Assert.Equal(50, Premiums.Each(1));
        Assert.Equal(25, Premiums.Each(2));
        Assert.Equal(0, Premiums.Each(0));
    }
}
