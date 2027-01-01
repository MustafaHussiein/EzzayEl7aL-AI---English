namespace EzzayEl7aL.Services;

public enum NetworkTier : byte { Poor = 0, Fair = 1, Good = 2, Excellent = 3 }

/// <summary>
/// Everything the call code needs to adapt to the link. One profile per tier.
/// Rough video bitrate budget (JPEG, per second) is noted so the tier thresholds
/// in <see cref="NetworkQuality.Classify"/> keep ~2-3x headroom.
/// </summary>
public sealed record NetworkProfile(
    NetworkTier Tier,
    int VideoWidth,
    int VideoHeight,
    int VideoFps,
    int JpegQuality,
    int FragmentSize,            // payload bytes per UDP video fragment
    int AudioJitterCapacity,     // max queued audio packets before dropping
    int AudioMinBufferBeforePlay // packets to collect before (re)starting playback
)
{
    public int FrameIntervalMs => 1000 / VideoFps;

    //                                              tier              w    h   fps  q   frag  jit min
    public static readonly NetworkProfile Poor = new(NetworkTier.Poor, 160, 120, 6, 35, 1000, 6, 3); // ~0.15 Mbps
    public static readonly NetworkProfile Fair = new(NetworkTier.Fair, 240, 180, 10, 45, 1200, 4, 2); // ~0.5  Mbps
    public static readonly NetworkProfile Good = new(NetworkTier.Good, 320, 240, 15, 60, 1200, 3, 1); // ~1.4  Mbps
    public static readonly NetworkProfile Excellent = new(NetworkTier.Excellent, 640, 480, 20, 60, 1400, 3, 1); // ~4-5  Mbps

    public static NetworkProfile Default => Fair;

    public static NetworkProfile FromTier(NetworkTier tier) => tier switch
    {
        NetworkTier.Poor => Poor,
        NetworkTier.Fair => Fair,
        NetworkTier.Good => Good,
        _ => Excellent
    };
}

public sealed class NetworkQuality
{
    public double RttMs { get; set; }
    public double JitterMs { get; set; }
    public double LossPercent { get; set; }
    /// <summary>Estimated upstream throughput to the peer in kbit/s, -1 when unknown.</summary>
    public double UpKbps { get; set; } = -1;
    /// <summary>True when the peer never answered (older build, firewall...). Tier is then Fair.</summary>
    public bool Unknown { get; set; }
    public NetworkTier Tier { get; set; } = NetworkTier.Fair;

    public static NetworkTier Classify(double rttMs, double jitterMs, double lossPercent, double upKbps)
    {
        var tier = NetworkTier.Excellent;
        void Cap(NetworkTier t) { if (t < tier) tier = t; }

        if (lossPercent > 10 || rttMs > 400 || jitterMs > 150) Cap(NetworkTier.Poor);
        else if (lossPercent > 4 || rttMs > 200 || jitterMs > 80) Cap(NetworkTier.Fair);
        else if (lossPercent > 1 || rttMs > 100 || jitterMs > 40) Cap(NetworkTier.Good);

        if (upKbps >= 0)
        {
            if (upKbps < 500) Cap(NetworkTier.Poor);
            else if (upKbps < 1500) Cap(NetworkTier.Fair);
            else if (upKbps < 8000) Cap(NetworkTier.Good);
        }
        else Cap(NetworkTier.Good); // no bandwidth figure -> never claim Excellent

        return tier;
    }

    public override string ToString() =>
        $"{Tier} (rtt {RttMs:F0} ms, jitter {JitterMs:F0} ms, loss {LossPercent:F0}%, up {(UpKbps < 0 ? "?" : UpKbps.ToString("F0"))} kbps)";
}