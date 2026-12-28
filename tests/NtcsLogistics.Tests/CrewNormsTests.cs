using NtcsLogistics.Core;
using Xunit;

namespace NtcsLogistics.Tests;

public class CrewNormsTests
{
    [Fact]
    public void One_person_gets_the_whole_worst_case()
    {
        var norms = CrewNorms.For(1);
        foreach (var (id, need) in CrewNorms.PerPerson) Assert.Equal(need.Worst, norms[id]);
    }

    [Fact]
    public void More_people_never_need_less()
    {
        for (var crew = 1; crew < 40; crew++)
            foreach (var id in CrewNorms.PerPerson.Keys)
                Assert.True(CrewNorms.For(crew + 1)[id] >= CrewNorms.For(crew)[id], $"{id}, {crew}");
    }
}
