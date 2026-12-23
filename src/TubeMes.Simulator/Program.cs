using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using TubeMes.Domain;
using TubeMes.Simulator;

// Usage:
//   TubeMes.Simulator                 -> generate and POST everything to the MES API in one call (MES_API_URL, MES_INGEST_KEY)
//   SIM_TRANSPORT=mqtt                -> orders over REST, machine events over MQTT like a PLC gateway (MQTT_HOST, MQTT_PORT)
//   TubeMes.Simulator --dump out.json -> generate and write the dataset to a file
var options = new SimulatorOptions
{
    Seed = int.TryParse(Environment.GetEnvironmentVariable("SIM_SEED"), out var seed) ? seed : 42,
};
if (DateTimeOffset.TryParse(Environment.GetEnvironmentVariable("SIM_NOW"), out var now))
    options = options with { SimulatedNow = now.ToUniversalTime() };

var dataset = Generator.Generate(options);
Console.WriteLine($"Generated seed={dataset.Seed} now={dataset.SimulatedNow:O} orders={dataset.Orders.Count} " +
                  $"records={dataset.Records.Count} downtimes={dataset.Downtimes.Count}");

var json = JsonSerializer.Serialize(dataset, Json.Options);

var dumpIndex = Array.IndexOf(args, "--dump");
if (dumpIndex >= 0)
{
    var path = args.Length > dumpIndex + 1 ? args[dumpIndex + 1] : "dataset.json";
    await File.WriteAllTextAsync(path, json);
    Console.WriteLine($"Wrote {path}");
    return 0;
}

var apiUrl = Environment.GetEnvironmentVariable("MES_API_URL") ?? "http://localhost:8080";
var ingestKey = Environment.GetEnvironmentVariable("MES_INGEST_KEY");
if (string.IsNullOrWhiteSpace(ingestKey))
{
    Console.Error.WriteLine("MES_INGEST_KEY is not set.");
    return 2;
}

using var http = new HttpClient { BaseAddress = new Uri(apiUrl), Timeout = TimeSpan.FromMinutes(2) };
http.DefaultRequestHeaders.Add("X-Api-Key", ingestKey);

if (string.Equals(Environment.GetEnvironmentVariable("SIM_TRANSPORT"), "mqtt", StringComparison.OrdinalIgnoreCase))
{
    var host = Environment.GetEnvironmentVariable("MQTT_HOST") ?? "localhost";
    var port = int.TryParse(Environment.GetEnvironmentVariable("MQTT_PORT"), out var p) ? p : 1883;
    var root = Environment.GetEnvironmentVariable("MQTT_TOPIC_ROOT") ?? ShopFloor.DefaultRoot;
    return await MqttReplay.RunAsync(dataset, http, host, port, root, Console.Out);
}

for (var attempt = 1; attempt <= 30; attempt++)
{
    try
    {
        using var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
        var response = await http.PostAsync("/api/ingest", content);
        var body = await response.Content.ReadAsStringAsync();
        if (response.IsSuccessStatusCode)
        {
            Console.WriteLine($"Ingested: {body}");
            return 0;
        }
        if (response.StatusCode == HttpStatusCode.Conflict)
        {
            Console.WriteLine($"MES already has data, nothing to do: {body}");
            return 0;
        }
        Console.Error.WriteLine($"Ingest failed ({(int)response.StatusCode}): {body}");
        return 1;
    }
    catch (HttpRequestException ex)
    {
        Console.WriteLine($"MES API not ready yet (attempt {attempt}/30): {ex.Message}");
        await Task.Delay(TimeSpan.FromSeconds(2));
    }
}
Console.Error.WriteLine("Gave up waiting for the MES API.");
return 1;
