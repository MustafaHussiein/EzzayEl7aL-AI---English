using BruTile;
using BruTile.Cache;
using BruTile.Predefined;
using BruTile.Web;
using SQLite;
using System.Net.Http;

namespace EzzayEl7aL.Services
{
    /// <summary>
    /// A single, app-wide tile source that:
    ///   1) fetches tiles from MapTiler while online, and
    ///   2) saves every tile it fetches into a local SQLite cache
    ///      (SqliteTileCache, below), so the SAME tile loads instantly, with
    ///      no network, next time — this is what makes the map "offline
    ///      capable" without shipping a fixed region of pre-baked tiles.
    ///
    /// PrewarmAroundAsync actively fetches (and therefore caches) the tiles
    /// around a coordinate while the device still has a connection, so a
    /// contact's area is already available before anyone opens the map
    /// screen there.
    /// </summary>
    public static class OfflineMapTiles
    {
        // TODO: get a free key at https://cloud.maptiler.com/account/keys/
        // (no billing setup required, unlike Google Maps).
        private const string MapTilerApiKey = "ObmzMDVA5iyWQnPKkNoZ";

        private static HttpTileSource? _tileSource;
        private static readonly SemaphoreSlim _initLock = new(1, 1);

        // BruTile 6.0 no longer owns an internal HttpClient for HttpTileSource —
        // the caller must supply one. Mapsui's own tile-fetch pipeline supplies
        // its own when rendering a TileLayer; this one is only for our explicit
        // PrewarmAroundAsync calls below.
        private static readonly HttpClient _httpClient = new();

        public static ITileSource GetTileSource()
        {
            if (_tileSource != null) return _tileSource;

            _initLock.Wait();
            try
            {
                if (_tileSource != null) return _tileSource;

                var cachePath = Path.Combine(FileSystem.AppDataDirectory, "map_tile_cache.sqlite");
                var cache = new SqliteTileCache(cachePath);

                var urlBuilder = new BasicUrlBuilder(
                    $"https://api.maptiler.com/maps/streets-v2/{{z}}/{{x}}/{{y}}.png?key={MapTilerApiKey}");

                _tileSource = new HttpTileSource(
                    new GlobalSphericalMercator(0, 19),
                    urlBuilder,
                    name: "MapTiler Streets (offline-cached)",
                    persistentCache: cache,
                    configureHttpRequestMessage: req =>
                        req.Headers.UserAgent.ParseAdd("EzzayEl7aL/1.0"));

                return _tileSource;
            }
            finally
            {
                _initLock.Release();
            }
        }

        /// <summary>
        /// Fetches (and thereby caches) the tiles around a coordinate at a
        /// few zoom levels, so that area works later with no connection.
        /// Safe to call often — HttpTileSource checks the persistent cache
        /// first internally, so an already-cached tile is skipped. Never
        /// throws: a failed prewarm (e.g. no connection right now) is a no-op.
        /// </summary>
        public static async Task PrewarmAroundAsync(
            double latitude, double longitude,
            int radiusTiles = 2, int minZoom = 12, int maxZoom = 15)
        {
            try
            {
                var source = (HttpTileSource)GetTileSource();

                for (int z = minZoom; z <= maxZoom; z++)
                {
                    var (col, row) = LatLonToTile(latitude, longitude, z);

                    for (int dx = -radiusTiles; dx <= radiusTiles; dx++)
                    for (int dy = -radiusTiles; dy <= radiusTiles; dy++)
                    {
                        var index = new TileIndex(col + dx, row + dy, z);
                        try
                        {
                            await source.GetTileAsync(_httpClient, new TileInfo { Index = index });
                        }
                        catch
                        {
                            // one missing tile (edge of world, transient network blip)
                            // shouldn't stop the rest of the prewarm
                        }
                    }
                }
            }
            catch
            {
                // no connection at all right now — the map will just show
                // whatever was already cached before, nothing to do here
            }
        }

        private static (int col, int row) LatLonToTile(double lat, double lon, int zoom)
        {
            double latRad = lat * Math.PI / 180.0;
            int n = 1 << zoom;
            int col = (int)((lon + 180.0) / 360.0 * n);
            int row = (int)((1.0 - Math.Log(Math.Tan(latRad) + 1.0 / Math.Cos(latRad)) / Math.PI) / 2.0 * n);
            return (col, row);
        }
    }

    /// <summary>
    /// A minimal disk-backed tile cache implementing BruTile's IPersistentCache.
    /// (There is no ready-made "SqlitePersistentCache" shipped by BruTile —
    /// that name only ever appeared in one user's own sample code — so this
    /// is a small hand-written one, built on sqlite-net-pcl, which is already
    /// pulled in transitively by BruTile.MbTiles.)
    /// </summary>
    internal sealed class SqliteTileCache : IPersistentCache<byte[]>
    {
        private readonly SQLiteConnection _db;
        static SqliteTileCache()
        {
            SQLitePCL.Batteries_V2.Init();   // runs once, before the first instance is created
        }
        private readonly object _lock = new();

        public SqliteTileCache(string path)
        {
            _db = new SQLiteConnection(path);
            _db.CreateTable<TileRow>();
        }

        private static string Key(TileIndex index) => $"{index.Level}_{index.Col}_{index.Row}";

        public void Add(TileIndex index, byte[] tile)
        {
            lock (_lock)
            {
                _db.InsertOrReplace(new TileRow { Key = Key(index), Data = tile });
            }
        }

        public byte[]? Find(TileIndex index)
        {
            lock (_lock)
            {
                return _db.Find<TileRow>(Key(index))?.Data;
            }
        }

        public void Remove(TileIndex index)
        {
            lock (_lock)
            {
                _db.Delete<TileRow>(Key(index));
            }
        }

        [Table("tiles")]
        private sealed class TileRow
        {
            [PrimaryKey, Column("key")]
            public string Key { get; set; } = "";

            [Column("data")]
            public byte[] Data { get; set; } = Array.Empty<byte>();
        }
    }
}
