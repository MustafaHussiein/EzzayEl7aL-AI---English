using System.Globalization;

namespace EzzayEl7aL.Services
{
    /// <summary>
    /// Parses NMEA 0183 sentences ($GPGGA, $GNGGA, $GPRMC, $GNRMC, and other
    /// talker-ID variants like $GL/$GA/$GB) as emitted by essentially every
    /// GNSS receiver (USB dongles, Bluetooth pucks, chipsets). Only the two
    /// sentence types that carry a position fix are handled.
    /// </summary>
    public static class NmeaParser
    {
        /// <summary>
        /// Tries to extract a lat/lon fix from one NMEA line. Returns false for
        /// any other sentence type, a sentence with no valid fix yet (e.g. RMC
        /// status 'V'), or malformed input — never throws.
        /// </summary>
        public static bool TryParseFix(string sentence, out double latitude, out double longitude)
        {
            latitude = 0;
            longitude = 0;

            if (string.IsNullOrWhiteSpace(sentence) || sentence[0] != '$')
                return false;

            // Strip checksum ("*47") if present; we don't reject on a bad/missing
            // checksum since some cheap dongles omit or miscompute it.
            var star = sentence.IndexOf('*');
            var body = star >= 0 ? sentence[..star] : sentence;
            var fields = body.Split(',');
            if (fields.Length == 0) return false;

            var type = fields[0].TrimStart('$');
            if (type.Length < 5) return false;
            var sentenceId = type.Substring(2); // strip 2-letter talker ID (GP/GN/GL/GA/GB...)

            try
            {
                if (sentenceId == "GGA" && fields.Length >= 6)
                {
                    // $--GGA,time,lat,N/S,lon,E/W,fixQuality,...
                    if (fields[6] == "0") return false; // fix quality 0 = no fix
                    return TryConvert(fields[2], fields[3], fields[4], fields[5], out latitude, out longitude);
                }

                if (sentenceId == "RMC" && fields.Length >= 7)
                {
                    // $--RMC,time,status(A/V),lat,N/S,lon,E/W,...
                    if (fields[2] != "A") return false; // 'V' = void / no fix
                    return TryConvert(fields[3], fields[4], fields[5], fields[6], out latitude, out longitude);
                }
            }
            catch
            {
                return false;
            }

            return false;
        }

        private static bool TryConvert(string rawLat, string ns, string rawLon, string ew,
            out double latitude, out double longitude)
        {
            latitude = 0;
            longitude = 0;

            if (string.IsNullOrEmpty(rawLat) || string.IsNullOrEmpty(rawLon))
                return false;

            latitude = ConvertDegrees(rawLat);
            if (ns == "S") latitude = -latitude;

            longitude = ConvertDegrees(rawLon);
            if (ew == "W") longitude = -longitude;

            return true;
        }

        // NMEA angle format is DDMM.MMMM (or DDDMM.MMMM for longitude) —
        // NOT decimal degrees. Convert to plain decimal degrees.
        private static double ConvertDegrees(string raw)
        {
            var value = double.Parse(raw, CultureInfo.InvariantCulture);
            var degrees = Math.Floor(value / 100.0);
            var minutes = value - degrees * 100.0;
            return degrees + minutes / 60.0;
        }
    }
}
