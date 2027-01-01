namespace EzzayEl7aL.Services
{
    /// <summary>
    /// A live position feed from external GNSS hardware (a USB dongle on
    /// Windows, a Bluetooth puck on Android), as opposed to the platform's
    /// own built-in location API. Implementations parse NMEA sentences
    /// (see NmeaParser) coming off a serial-like connection.
    /// </summary>
    public interface IExternalGnssSource
    {
        /// <summary>True once connected and at least one valid fix received.</summary>
        bool HasFix { get; }

        /// <summary>The most recent fix, or null if none received yet.</summary>
        (double latitude, double longitude)? LastFix { get; }

        /// <summary>UTC time the last fix was received, for freshness checks.</summary>
        DateTime? LastFixTimeUtc { get; }

        /// <summary>Raised every time a new fix is parsed.</summary>
        event Action<double, double>? FixReceived;

        /// <summary>
        /// Opens the connection (COM port / Bluetooth socket) and starts
        /// reading. Returns false if the configured device isn't available
        /// (not plugged in, not paired, wrong port, etc.) — callers should
        /// fall back to the platform's built-in location API in that case.
        /// </summary>
        Task<bool> ConnectAsync();

        void Disconnect();
    }
}
