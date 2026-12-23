using System.Text.Json;
using TubeMes.Domain;
using TubeMes.Simulator;

namespace TubeMes.UnitTests;

public class SimulatorTests
{
    private static readonly SimulationDataset Default = Generator.Generate();

    [Fact]
    public void Same_seed_gives_identical_dataset()
    {
        var a = JsonSerializer.Serialize(Generator.Generate(), Json.Options);
        var b = JsonSerializer.Serialize(Generator.Generate(), Json.Options);
        Assert.Equal(a, b);
    }

    [Fact]
    public void Different_seed_gives_different_dataset()
    {
        var a = JsonSerializer.Serialize(Generator.Generate(new SimulatorOptions { Seed = 1 }), Json.Options);
        var b = JsonSerializer.Serialize(Generator.Generate(new SimulatorOptions { Seed = 2 }), Json.Options);
        Assert.NotEqual(a, b);
    }

    [Fact]
    public void Stops_never_overlap_on_the_same_machine()
    {
        foreach (var g in Default.Downtimes.GroupBy(d => d.MachineCode))
        {
            var list = g.OrderBy(d => d.Start).ToList();
            for (var i = 1; i < list.Count; i++)
                Assert.True(list[i - 1].End is not null && list[i - 1].End <= list[i].Start, $"Overlap on {g.Key} at event {list[i].Id}");
        }
    }

    [Fact]
    public void Counts_are_physically_possible()
    {
        Assert.All(Default.Records, r =>
        {
            Assert.True(r.GoodQty >= 0 && r.ScrapQty >= 0);
            var machine = Default.Machines.Single(m => m.Code == r.MachineCode);
            var maxTubes = (r.End - r.Start).TotalSeconds / machine.IdealCycleTimeSeconds;
            Assert.True(r.GoodQty + r.ScrapQty <= maxTubes + 1, $"Record {r.Id} makes more than ideal speed allows");
        });
    }

    [Fact]
    public void Scripted_weld_incident_happens_yesterday()
    {
        var day = new DateTimeOffset(Default.SimulatedNow.UtcDateTime.Date.AddDays(-1), TimeSpan.Zero);
        var impeder = Default.Downtimes
            .Where(d => d.MachineCode == "WELD-01" && d.ReasonCode == "IMPEDER_FAILURE" && d.Start >= day && d.Start < day.AddDays(1))
            .Sum(d => (d.End!.Value - d.Start).TotalMinutes);
        Assert.Equal(150, impeder);
    }

    [Fact]
    public void Welder_is_stopped_now_with_an_unclassified_stop()
    {
        var weld = Default.Statuses.Single(s => s.MachineCode == "WELD-01");
        Assert.Equal(MachineState.Stopped, weld.State);
        var ev = Default.Downtimes.Single(d => d.Id == weld.OpenDowntimeEventId);
        Assert.Null(ev.End);
        Assert.Null(ev.ReasonCode);
    }

    [Fact]
    public void Queue_has_released_orders_to_reprioritise()
    {
        Assert.Equal(1, Default.Orders.Count(o => o.Status == OrderStatus.InProgress));
        Assert.True(Default.Orders.Count(o => o.Status == OrderStatus.Released) >= 3);
    }
}
