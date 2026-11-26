namespace Dealio.Application.DTOs.Products;

using System.Text.Json.Serialization;

// Mirrors forecast/app.py's PredictResponse. Every field is optional except
// Available so the UI can render nothing at all when the service is down.
public class PriceForecastResponse
{
    public bool Available { get; set; }
    public string? Reason { get; set; }
    public int HorizonDays { get; set; } = 7;
    public int Points { get; set; }
    public double? DropProbability { get; set; }

    // "wait" when a drop is likely inside the horizon, otherwise "buy".
    public string? Recommendation { get; set; }
    public double? ExpectedChangePct { get; set; }
    public string? Model { get; set; }
    public string? ModelVersion { get; set; }
    public string? TrainedAt { get; set; }
    public PriceForecastBaseline? Baseline { get; set; }

    // Measured server-side, excluding the HTTP hop, and always logged.
    public long LatencyMs { get; set; }
    public string? Currency { get; set; }
}

public class PriceForecastBaseline
{
    public string? Model { get; set; }
    public double Probability { get; set; }
    public double Threshold { get; set; }
    public string? Recommendation { get; set; }
}

public class PriceForecastPoint
{
    [JsonPropertyName("date")]
    public DateTime Date { get; set; }

    [JsonPropertyName("price")]
    public decimal Price { get; set; }
}
