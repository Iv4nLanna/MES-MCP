using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace TubeMes.IntegrationTests;

/// <summary>The feed behind the dashboard's "AI is looking at…": only calls with the MCP key, with the status they got.</summary>
[Collection("mes")]
public class ActivityApiTests(MesFixture fx)
{
    [Fact]
    public async Task Only_calls_with_the_mcp_key_appear_and_a_refused_apply_keeps_its_409()
    {
        using var ai = fx.Client(MesFixture.McpKey, "ai-agent via mcp (test)");
        using var dashboard = fx.Client();
        var lots = (await dashboard.GetFromJsonAsync<JsonElement>("/api/trace?order_code=PO-0014")).GetProperty("lots");
        var lot = lots[0].GetProperty("lot_code").GetString();
        var start = await dashboard.GetFromJsonAsync<JsonElement>("/api/activity");
        Assert.Empty(start.GetProperty("items").EnumerateArray());

        await dashboard.GetAsync("/api/machines");
        await ai.GetAsync("/api/oee?machine_code=CUT-01");
        var proposal = await ai.PostAsJsonAsync("/api/changes/lot-hold", new { lot_code = lot, reason = "Diameter drift, inspect before shipping" });
        Assert.True(proposal.IsSuccessStatusCode, await proposal.Content.ReadAsStringAsync());
        var id = (await MesFixture.ReadJson(proposal)).GetProperty("change_id").GetString();
        var apply = await ai.PostAsync($"/api/changes/{id}/apply", null);
        Assert.Equal(HttpStatusCode.Conflict, apply.StatusCode);

        // Leave nothing pending for the other tests of this collection.
        using var person = fx.Client(MesFixture.ApproverKey, "supervisor");
        (await person.PostAsJsonAsync($"/api/changes/{id}/reject", new { comment = "test" })).EnsureSuccessStatusCode();

        var feed = await dashboard.GetFromJsonAsync<JsonElement>($"/api/activity?after={start.GetProperty("seq").GetInt64()}");
        var items = feed.GetProperty("items").EnumerateArray().Select(i => (Path: i.GetProperty("path").GetString(), Status: i.GetProperty("status").GetInt32())).ToList();
        Assert.Equal(["/api/oee", "/api/changes/lot-hold", $"/api/changes/{id}/apply"], items.Select(i => i.Path));
        Assert.Equal(409, items[^1].Status);
        Assert.Equal("CUT-01", feed.GetProperty("items")[0].GetProperty("machine_code").GetString());
    }
}
