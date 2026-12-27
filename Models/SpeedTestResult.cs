using System.Text.Json.Serialization;

namespace LiberaEspaco.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ConnectionKind { Unknown, Cable, WiFi, Mobile, Virtual }

/// <summary>Resultado de um teste de velocidade. Null = não medido. O IP público nunca entra aqui.</summary>
public sealed record SpeedTestResult
{
    public DateTime When { get; init; }
    public double DownloadMbps { get; init; }
    public double? UploadMbps { get; init; }
    public double? PingMs { get; init; }
    public double? JitterMs { get; init; }
    /// <summary>Ping com a rede ocupada (pior mediana entre download e upload).</summary>
    public double? LoadedPingMs { get; init; }
    public long BytesUsed { get; init; }
    public ConnectionKind Connection { get; init; }
    public double? LinkMbps { get; init; }
    /// <summary>Servidor que mediu, quando não foi a Cloudflare.</summary>
    public string? Server { get; init; }
    /// <summary>Servidor do upload, quando a Cloudflare recusou só essa parte.</summary>
    public string? UploadServer { get; init; }
}
