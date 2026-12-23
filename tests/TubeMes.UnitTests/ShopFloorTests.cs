using System.Text.Json;
using TubeMes.Domain;
using TubeMes.Simulator;

namespace TubeMes.UnitTests;

public class ShopFloorTests
{
    private static readonly SimulationDataset Ds = Generator.Generate();

    [Fact]
    public void Every_shop_floor_event_becomes_exactly_one_message_and_the_end_marker_is_last()
    {
        var msgs = ShopFloor.Messages(Ds);
        int Count(string kind) => msgs.Count(m => ShopFloor.TryParse(m.Topic, ShopFloor.DefaultRoot, out _, out var k) && k == kind);
        Assert.Equal(Ds.Records.Count, Count(ShopFloor.Counts));
        Assert.Equal(Ds.Downtimes.Count, Count(ShopFloor.Stops));
        Assert.Equal(Ds.CoilUsages.Count, Count(ShopFloor.CoilKind));
        Assert.Equal(Ds.Measurements.Count, Count(ShopFloor.Quality));
        Assert.Equal(Ds.Statuses.Count, Count(ShopFloor.State));
        Assert.Equal($"{ShopFloor.DefaultRoot}/replay", msgs[^1].Topic);
        Assert.All(msgs.Where(m => m.Topic.EndsWith("/state")), m => Assert.True(m.Retain));
        Assert.All(msgs.Where(m => !m.Topic.EndsWith("/state")), m => Assert.False(m.Retain));
    }

    [Fact]
    public void Events_are_sent_in_time_order_like_a_plc_would()
    {
        var events = ShopFloor.Messages(Ds).Where(m => !m.Topic.EndsWith("/state") && !m.Topic.EndsWith("/replay")).ToList();
        Assert.True(events.Zip(events.Skip(1)).All(p => p.First.At <= p.Second.At));
    }

    [Fact]
    public void Payloads_round_trip_through_json()
    {
        var stop = ShopFloor.Messages(Ds).First(m => m.Payload is DowntimeEvent { ReasonCode: null, End: null });
        var back = JsonSerializer.Deserialize<DowntimeEvent>(JsonSerializer.Serialize(stop.Payload, stop.Payload.GetType(), Json.Options), Json.Options)!;
        var original = (DowntimeEvent)stop.Payload;
        Assert.Equal((original.Id, original.MachineCode, original.Start, original.End, original.ReasonCode), (back.Id, back.MachineCode, back.Start, back.End, back.ReasonCode));

        var coil = ShopFloor.Messages(Ds).First(m => m.Payload is ShopFloor.CoilLoaded);
        var json = JsonSerializer.Serialize(coil.Payload, coil.Payload.GetType(), Json.Options);
        Assert.Contains("\"heat_number\"", json);
        var c = JsonSerializer.Deserialize<ShopFloor.CoilLoaded>(json, Json.Options)!;
        Assert.Equal(((ShopFloor.CoilLoaded)coil.Payload).Usage.MetersUsed, c.Usage.MetersUsed);
    }

    [Theory]
    [InlineData("tubemill/plant-1/line-1/WELD-01/stops", true, "WELD-01", "stops")]
    [InlineData("tubemill/plant-1/line-1/CUT-01/quality/OD", true, "CUT-01", "quality")]
    [InlineData("tubemill/plant-1/line-1/replay", true, null, "replay")]
    [InlineData("tubemill/plant-1/line-1/WELD-01/temperature", false, null, "")]
    [InlineData("othermill/line-1/WELD-01/stops", false, null, "")]
    public void Topics_parse_into_machine_and_kind(string topic, bool ok, string? machine, string kind)
    {
        Assert.Equal(ok, ShopFloor.TryParse(topic, ShopFloor.DefaultRoot, out var m, out var k));
        Assert.Equal(machine, m);
        Assert.Equal(kind, k);
    }
}
