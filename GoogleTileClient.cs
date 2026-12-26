using System;
using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace AVMap
{
    public static class GoogleTileClient
    {
        private static readonly HttpClient client = new HttpClient();
        private static readonly string cacheFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AVMap", "Cache");
        private static readonly ConcurrentDictionary<string, byte> knownMissingTiles = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);

        static GoogleTileClient()
        {
            try
            {
                // Kích hoạt giao thức bảo mật TLS 1.2 và tăng giới hạn kết nối đồng thời cho .NET Framework
                System.Net.ServicePointManager.SecurityProtocol |= System.Net.SecurityProtocolType.Tls12 | (System.Net.SecurityProtocolType)3072;
                System.Net.ServicePointManager.DefaultConnectionLimit = 64;
            }
            catch { }

            if (!Directory.Exists(cacheFolder))
            {
                Directory.CreateDirectory(cacheFolder);
            }
            try
            {
                // Tự động dọn sạch các tile cũ có thể bị lưu lỗi trước đó
                string[] patterns = new[] { "osm_*.*", "cyclosm_*.*", "opentopo_*.*", "*_stitched_*.*" };
                foreach (var p in patterns)
                {
                    foreach (var f in Directory.GetFiles(cacheFolder, p))
                    {
                        try { File.Delete(f); } catch { }
                    }
                }
            }
            catch { }
            client.Timeout = TimeSpan.FromSeconds(5);
            client.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36");
        }

        public static string ActiveMapType { get; set; } = "y"; // "y" (Hybrid), "s" (Satellite), "m" (Road), "p" (Terrain)

        public static void ClearStitchedCache()
        {
            try
            {
                if (Directory.Exists(cacheFolder))
                {
                    foreach (var file in Directory.GetFiles(cacheFolder, "*_stitched_*.png"))
                    {
                        try { File.Delete(file); } catch { }
                    }
                    foreach (var file in Directory.GetFiles(cacheFolder, "osm_*.*"))
                    {
                        try { File.Delete(file); } catch { }
                    }
                    foreach (var file in Directory.GetFiles(cacheFolder, "cyclosm_*.*"))
                    {
                        try { File.Delete(file); } catch { }
                    }
                    foreach (var file in Directory.GetFiles(cacheFolder, "opentopo_*.*"))
                    {
                        try { File.Delete(file); } catch { }
                    }
                    foreach (var file in Directory.GetFiles(cacheFolder, "esritopo_*.*"))
                    {
                        try { File.Delete(file); } catch { }
                    }
                }
            }
            catch { }
        }

        public static void ClearAllTileCache()
        {
            knownMissingTiles.Clear();
            try
            {
                if (Directory.Exists(cacheFolder))
                {
                    foreach (var file in Directory.GetFiles(cacheFolder))
                    {
                        try { File.Delete(file); } catch { }
                    }
                }
            }
            catch { }
        }

        private static string GetTileExtension(string mapType)
        {
            return (mapType == "svv" || mapType == "osm" || mapType == "opentopo" || mapType == "cyclosm") ? "png" : "jpg";
        }

        private static Bitmap TryLoadTileFromCache(string filePath)
        {
            if (!File.Exists(filePath)) return null;
            try
            {
                var fi = new FileInfo(filePath);
                if (fi.Length > 500)
                {
                    using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                    using (var tmp = new Bitmap(fs))
                    {
                        return new Bitmap(tmp);
                    }
                }
                else
                {
                    File.Delete(filePath);
                }
            }
            catch { }
            return null;
        }

        private static Bitmap DecodeBitmapSafe(byte[] data, int minLength = 500)
        {
            if (data == null || data.Length <= minLength) return null;
            try
            {
                using (var ms = new MemoryStream(data))
                using (var tmp = new Bitmap(ms))
                {
                    if (tmp.Width <= 0 || tmp.Height <= 0) return null;
                    return new Bitmap(tmp);
                }
            }
            catch
            {
                return null;
            }
        }

        private static void SaveTileBitmapToCache(Bitmap bmp, string filePath, string ext)
        {
            if (bmp == null || string.IsNullOrEmpty(filePath)) return;
            try
            {
                if (string.Equals(ext, "png", StringComparison.OrdinalIgnoreCase))
                {
                    bmp.Save(filePath, ImageFormat.Png);
                }
                else
                {
                    ImageCodecInfo jpgEncoder = null;
                    foreach (var codec in ImageCodecInfo.GetImageEncoders())
                    {
                        if (codec.FormatID == ImageFormat.Jpeg.Guid) { jpgEncoder = codec; break; }
                    }
                    if (jpgEncoder != null)
                    {
                        using (var ep = new EncoderParameters(1))
                        {
                            ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 92L);
                            bmp.Save(filePath, jpgEncoder, ep);
                        }
                    }
                    else
                    {
                        bmp.Save(filePath, ImageFormat.Jpeg);
                    }
                }
            }
            catch { }
        }

        private static Bitmap CropAndUpscaleFromParent(Bitmap parentBmp, int x, int y, int offset)
        {
            if (parentBmp == null || offset <= 0) return null;
            try
            {
                int factor = 1 << offset;
                int subW = Math.Max(1, parentBmp.Width / factor);
                int subH = Math.Max(1, parentBmp.Height / factor);
                int subX = (x & (factor - 1)) * subW;
                int subY = (y & (factor - 1)) * subH;

                Bitmap subBmp = new Bitmap(256, 256, PixelFormat.Format24bppRgb);
                using (Graphics g = Graphics.FromImage(subBmp))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.CompositingQuality = CompositingQuality.HighQuality;
                    g.SmoothingMode = SmoothingMode.HighQuality;
                    g.DrawImage(parentBmp, new Rectangle(0, 0, 256, 256), new Rectangle(subX, subY, subW, subH), GraphicsUnit.Pixel);
                }
                return subBmp;
            }
            catch
            {
                return null;
            }
        }

        public static async Task<Bitmap> DownloadTileAsync(int x, int y, int z, string mapType)
        {
            if (z < 1) z = 1;
            if (string.IsNullOrEmpty(mapType)) mapType = "y";

            // Street View overlay là nét phủ trong suốt: không lùi zoom cha để tránh phóng to nét vẽ
            if (mapType == "svv")
            {
                var (svvBmp, _) = await DownloadDirectOrCachedTileAsync(x, y, z, mapType).ConfigureAwait(false);
                return svvBmp;
            }

            // OpenTopoMap chỉ có dữ liệu gốc đến zoom 17: lùi thẳng về zoom 17 (và fallback thêm nếu cần)
            if (mapType == "opentopo" && z > 17)
            {
                string extTopo = GetTileExtension(mapType);
                string filePathTopo = Path.Combine(cacheFolder, $"{mapType.Replace(",", "_")}_{z}_{x}_{y}.{extTopo}");
                Bitmap cachedTopo = TryLoadTileFromCache(filePathTopo);
                if (cachedTopo != null) return cachedTopo;

                int diff = z - 17;
                Bitmap parentTopo = await DownloadTileWithFallbackAsync(x >> diff, y >> diff, 17, mapType, 3).ConfigureAwait(false);
                if (parentTopo != null)
                {
                    try
                    {
                        Bitmap subBmp = CropAndUpscaleFromParent(parentTopo, x, y, diff);
                        if (subBmp != null)
                        {
                            SaveTileBitmapToCache(subBmp, filePathTopo, extTopo);
                            return subBmp;
                        }
                    }
                    finally
                    {
                        parentTopo.Dispose();
                    }
                }
                return null;
            }

            return await DownloadTileWithFallbackAsync(x, y, z, mapType, 3).ConfigureAwait(false);
        }

        private static async Task<Bitmap> DownloadTileWithFallbackAsync(int x, int y, int z, string mapType, int maxFallbackLevels)
        {
            string safeType = mapType.Replace(",", "_");
            string ext = GetTileExtension(mapType);
            string filePath = Path.Combine(cacheFolder, $"{safeType}_{z}_{x}_{y}.{ext}");

            var (directBmp, isConfirmedMissing) = await DownloadDirectOrCachedTileAsync(x, y, z, mapType).ConfigureAwait(false);
            if (directBmp != null)
            {
                return directBmp;
            }

            // Lùi zoom cha (z-1, z-2, z-3) tối đa maxFallbackLevels bậc khi server trả 404 / lỗi / ảnh rỗng
            for (int offset = 1; offset <= maxFallbackLevels && (z - offset) >= 1; offset++)
            {
                int parentZ = z - offset;
                int parentX = x >> offset;
                int parentY = y >> offset;

                var (parentBmp, _) = await DownloadDirectOrCachedTileAsync(parentX, parentY, parentZ, mapType).ConfigureAwait(false);
                if (parentBmp != null)
                {
                    try
                    {
                        Bitmap subBmp = CropAndUpscaleFromParent(parentBmp, x, y, offset);
                        if (subBmp != null)
                        {
                            if (isConfirmedMissing)
                            {
                                SaveTileBitmapToCache(subBmp, filePath, ext);
                            }
                            return subBmp;
                        }
                    }
                    finally
                    {
                        parentBmp.Dispose();
                    }
                }
            }

            return null;
        }

        private static async Task<(Bitmap bmp, bool isConfirmedMissing)> DownloadDirectOrCachedTileAsync(int x, int y, int z, string mapType)
        {
            string safeType = mapType.Replace(",", "_");
            string ext = GetTileExtension(mapType);
            string tileKey = $"{safeType}_{z}_{x}_{y}";
            string fileName = $"{tileKey}.{ext}";
            string filePath = Path.Combine(cacheFolder, fileName);

            Bitmap cached = TryLoadTileFromCache(filePath);
            if (cached != null)
            {
                return (cached, false);
            }

            if (knownMissingTiles.ContainsKey(tileKey))
            {
                return (null, true);
            }

            int serverIndex = Math.Abs((x + y) % 4);

            if (mapType == "opentopo")
            {
                char[] subs = new[] { 'a', 'b', 'c' };
                char sub = subs[Math.Abs((x + y) % 3)];
                string[] urls = new[]
                {
                    $"https://{sub}.tile.opentopomap.org/{z}/{x}/{y}.png",
                    $"https://server.arcgisonline.com/ArcGIS/rest/services/World_Topo_Map/MapServer/tile/{z}/{y}/{x}.jpg"
                };

                bool saw404 = false;
                foreach (var candidateUrl in urls)
                {
                    var (bmp, is404) = await FetchUrlToBitmapAndCacheAsync(candidateUrl, filePath, 1000).ConfigureAwait(false);
                    if (bmp != null) return (bmp, false);
                    if (is404) saw404 = true;
                }
                if (saw404) knownMissingTiles[tileKey] = 1;
                return (null, saw404);
            }

            if (mapType == "cyclosm")
            {
                char[] subs = new[] { 'a', 'b', 'c' };
                char sub = subs[Math.Abs((x + y) % 3)];
                string cyclosmUrl = $"https://{sub}.tile-cyclosm.openstreetmap.fr/cyclosm/{z}/{x}/{y}.png";
                bool saw404 = false;

                try
                {
                    using (var req = new HttpRequestMessage(HttpMethod.Get, cyclosmUrl))
                    {
                        req.Headers.Referrer = new Uri("https://a.tile-cyclosm.openstreetmap.fr");
                        req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/62.0.3202.94 Safari/537.36");
                        req.Headers.TryAddWithoutValidation("Accept", "image/avif,image/webp,image/apng,image/svg+xml,image/*,*/*;q=0.8");

                        using (var resp = await client.SendAsync(req, HttpCompletionOption.ResponseContentRead).ConfigureAwait(false))
                        {
                            if (resp.StatusCode == HttpStatusCode.NotFound)
                            {
                                saw404 = true;
                            }
                            else if (resp.IsSuccessStatusCode)
                            {
                                byte[] data = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                                Bitmap bmp = DecodeBitmapSafe(data, 1000);
                                if (bmp != null)
                                {
                                    try { File.WriteAllBytes(filePath, data); } catch { }
                                    return (bmp, false);
                                }
                            }
                        }
                    }
                }
                catch { }

                string fallbackUrl = $"https://{sub}.tile.openstreetmap.fr/hot/{z}/{x}/{y}.png";
                var (hotBmp, hot404) = await FetchUrlToBitmapAndCacheAsync(fallbackUrl, filePath, 1000).ConfigureAwait(false);
                if (hotBmp != null) return (hotBmp, false);
                if (saw404 && hot404) knownMissingTiles[tileKey] = 1;
                return (null, saw404 || hot404);
            }

            if (mapType == "osm")
            {
                char[] subs = new[] { 'a', 'b', 'c' };
                char sub = subs[Math.Abs((x + y) % 3)];
                string[] urls = new[]
                {
                    $"https://{sub}.tile.openstreetmap.fr/hot/{z}/{x}/{y}.png",
                    $"https://tile.openstreetmap.org/{z}/{x}/{y}.png"
                };

                bool saw404 = false;
                foreach (var candidateUrl in urls)
                {
                    var (bmp, is404) = await FetchUrlToBitmapAndCacheAsync(candidateUrl, filePath, 500).ConfigureAwait(false);
                    if (bmp != null) return (bmp, false);
                    if (is404) saw404 = true;
                }
                if (saw404) knownMissingTiles[tileKey] = 1;
                return (null, saw404);
            }

            string url;
            if (mapType == "svv")
            {
                url = $"https://mt{serverIndex}.google.com/mapslt?lyrs=svv&x={x}&y={y}&z={z}&w=256&h=256&hl=en&style=40,18";
            }
            else if (mapType == "bing")
            {
                string quadKey = TileXYToQuadKey(x, y, z);
                url = $"https://ecn.t{serverIndex}.tiles.virtualearth.net/tiles/a{quadKey}.jpeg?g=1";
            }
            else if (mapType == "esri")
            {
                url = $"https://server.arcgisonline.com/ArcGIS/rest/services/World_Imagery/MapServer/tile/{z}/{y}/{x}.jpg";
            }
            else if (mapType == "esritopo")
            {
                url = $"https://server.arcgisonline.com/ArcGIS/rest/services/World_Topo_Map/MapServer/tile/{z}/{y}/{x}.jpg";
            }
            else
            {
                url = $"https://mt{serverIndex}.google.com/vt/lyrs={mapType}&x={x}&y={y}&z={z}";
            }

            var (resBmp, res404) = await FetchUrlToBitmapAndCacheAsync(url, filePath, 500).ConfigureAwait(false);
            if (resBmp == null && res404 && mapType != "svv")
            {
                knownMissingTiles[tileKey] = 1;
            }
            return (resBmp, res404);
        }

        private static async Task<(Bitmap bmp, bool is404)> FetchUrlToBitmapAndCacheAsync(string url, string filePath, int minBytes)
        {
            try
            {
                using (var resp = await client.GetAsync(url, HttpCompletionOption.ResponseContentRead).ConfigureAwait(false))
                {
                    if (resp.StatusCode == HttpStatusCode.NotFound)
                    {
                        return (null, true);
                    }
                    if (!resp.IsSuccessStatusCode)
                    {
                        return (null, false);
                    }

                    byte[] data = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                    if (data == null || data.Length <= minBytes)
                    {
                        return (null, true);
                    }

                    Bitmap bmp = DecodeBitmapSafe(data, minBytes);
                    if (bmp != null)
                    {
                        try { File.WriteAllBytes(filePath, data); } catch { }
                        return (bmp, false);
                    }
                    return (null, true);
                }
            }
            catch
            {
                return (null, false);
            }
        }

        public static async Task<string> StitchTilesToFileAsync(
            int minTileX, int maxTileX, int minTileY, int maxTileY, int zoom, string mapType,
            Action<int, int> onTileProgress = null,
            Action onStitching = null)
        {
            int tileCountX = maxTileX - minTileX + 1;
            int tileCountY = maxTileY - minTileY + 1;

            if (tileCountX <= 0 || tileCountY <= 0 || tileCountX > 48 || tileCountY > 48 || (tileCountX * tileCountY) > 1600) return null;

            int bmpWidth = tileCountX * 256;
            int bmpHeight = tileCountY * 256;

            PixelFormat format = (mapType == "svv") ? PixelFormat.Format32bppArgb : PixelFormat.Format24bppRgb;

            using (Bitmap bigBmp = new Bitmap(bmpWidth, bmpHeight, format))
            using (Graphics g = Graphics.FromImage(bigBmp))
            {
                if (mapType == "svv")
                {
                    g.Clear(Color.Transparent);
                }
                else
                {
                    g.Clear(Color.Black);
                }

                int totalTiles = tileCountX * tileCountY;
                int doneCount = 0;
                var tasks = new Task<(int x, int y, Bitmap bmp)>[totalTiles];
                int idx = 0;

                for (int ty = minTileY; ty <= maxTileY; ty++)
                {
                    for (int tx = minTileX; tx <= maxTileX; tx++)
                    {
                        int curX = tx;
                        int curY = ty;
                        tasks[idx++] = Task.Run(async () =>
                        {
                            var bmp = await DownloadTileAsync(curX, curY, zoom, mapType).ConfigureAwait(false);
                            if (onTileProgress != null)
                            {
                                int done = Interlocked.Increment(ref doneCount);
                                onTileProgress.Invoke(done, totalTiles);
                            }
                            return (curX, curY, bmp);
                        });
                    }
                }

                var results = await Task.WhenAll(tasks).ConfigureAwait(false);
                onStitching?.Invoke();
                foreach (var item in results)
                {
                    if (item.bmp != null)
                    {
                        int px = (item.x - minTileX) * 256;
                        int py = (item.y - minTileY) * 256;
                        g.DrawImage(item.bmp, px, py, 256, 256);
                        item.bmp.Dispose();
                    }
                }

                if (mapType == "svv")
                {
                    EnhanceStreetViewCoverage(bigBmp);
                }

                string safeType = mapType.Replace(",", "_");
                string outPath = Path.Combine(cacheFolder, $"{safeType}_stitched_{DateTime.Now.Ticks}.png");
                bigBmp.Save(outPath, ImageFormat.Png);
                return outPath;
            }
        }

        private static void EnhanceStreetViewCoverage(Bitmap bmp)
        {
            try
            {
                int w = bmp.Width;
                int h = bmp.Height;
                var rect = new Rectangle(0, 0, w, h);
                BitmapData data = bmp.LockBits(rect, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
                try
                {
                    int stride = Math.Abs(data.Stride);
                    byte[] bytes = new byte[stride * h];
                    System.Runtime.InteropServices.Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);

                    // Chuẩn hóa nét vẽ: Giữ nguyên độ thanh mảnh tự nhiên từ Google (không dilate làm dày thô),
                    // chuyển sang màu Xanh Hoàng Gia (Royal Blue - #1A73E8) chuẩn Spatial Manager & Google Street View:
                    // R = 26, G = 115, B = 232
                    for (int y = 0; y < h; y++)
                    {
                        int rowOffset = y * stride;
                        for (int x = 0; x < w; x++)
                        {
                            int idx = rowOffset + x * 4;
                            byte a = bytes[idx + 3];
                            if (a > 15)
                            {
                                bytes[idx] = 232;       // B
                                bytes[idx + 1] = 115;   // G
                                bytes[idx + 2] = 26;    // R
                                bytes[idx + 3] = 255;   // A (Opaque 100% để hiển thị sắc nét trong AutoCAD)
                            }
                            else
                            {
                                bytes[idx] = 0;
                                bytes[idx + 1] = 0;
                                bytes[idx + 2] = 0;
                                bytes[idx + 3] = 0;     // Trong suốt hoàn toàn
                            }
                        }
                    }

                    System.Runtime.InteropServices.Marshal.Copy(bytes, 0, data.Scan0, bytes.Length);
                }
                finally
                {
                    bmp.UnlockBits(data);
                }
            }
            catch { }
        }

        public static string TileXYToQuadKey(int tileX, int tileY, int zoom)
        {
            var quadKey = new System.Text.StringBuilder();
            for (int i = zoom; i > 0; i--)
            {
                int digit = 0;
                int mask = 1 << (i - 1);
                if ((tileX & mask) != 0)
                {
                    digit++;
                }
                if ((tileY & mask) != 0)
                {
                    digit += 2;
                }
                quadKey.Append(digit);
            }
            return quadKey.ToString();
        }

        /// <summary>
        /// Tính cấp zoom tối ưu để cạnh dài nhất của vùng quét đạt xấp xỉ độ phân giải đích (targetPixels).
        /// </summary>
        public static int CalculateOptimalZoomForTargetPixels(
            double widthMeters,
            double heightMeters,
            double centerLat,
            int targetPixels,
            int minZoom = 12,
            int maxZoom = 21)
        {
            double maxSideMeters = Math.Max(1.0, Math.Max(widthMeters, heightMeters));
            double desiredMpp = maxSideMeters / Math.Max(1, targetPixels);
            double latRad = centerLat * Math.PI / 180.0;
            double cosLat = Math.Max(0.01, Math.Cos(latRad));
            double rawZ = Math.Log(156543.03392804097 * cosLat / desiredMpp) / Math.Log(2.0);
            int z = (int)Math.Round(rawZ);
            return Math.Max(minZoom, Math.Min(maxZoom, z));
        }

        /// <summary>
        /// Chuyển đổi tọa độ WGS-84 (Lat, Lon) sang tọa độ pixel toàn cục Web Mercator tại cấp zoom chỉ định.
        /// </summary>
        public static (double px, double py) LatLonToWorldPixel(double latDeg, double lonDeg, int zoom)
        {
            double worldPixels = 256.0 * Math.Pow(2.0, zoom);
            double px = (lonDeg + 180.0) / 360.0 * worldPixels;
            double sinLat = Math.Sin(latDeg * Math.PI / 180.0);
            sinLat = Math.Max(-0.9999, Math.Min(0.9999, sinLat));
            double py = (0.5 - Math.Log((1.0 + sinLat) / (1.0 - sinLat)) / (4.0 * Math.PI)) * worldPixels;
            return (px, py);
        }

        /// <summary>
        /// Nắn phối cảnh 4 góc từ ảnh Web Mercator ghép sang hình chữ nhật phẳng VN-2000 bằng thuật toán
        /// Projective Homography 3x3 thuần C# + nội suy sắc nét Catmull-Rom Bicubic đa luồng trên LockBits.
        /// Không phụ thuộc thư viện ngoài (chạy độc lập 100% chỉ với 1 file DLL).
        /// </summary>
        public static bool WarpMercatorToFlatVN2000(
            string stitchedImagePath,
            string outputImagePath,
            double nwSrcX, double nwSrcY,
            double neSrcX, double neSrcY,
            double seSrcX, double seSrcY,
            double swSrcX, double swSrcY,
            int outWidth,
            int outHeight,
            Action<int> onWarpPercent = null)
        {
            if (string.IsNullOrEmpty(stitchedImagePath) || !File.Exists(stitchedImagePath)) return false;
            if (outWidth <= 0 || outHeight <= 0) return false;

            string outDir = Path.GetDirectoryName(outputImagePath);
            if (!string.IsNullOrEmpty(outDir) && !Directory.Exists(outDir))
            {
                Directory.CreateDirectory(outDir);
            }

            string ext = Path.GetExtension(outputImagePath)?.ToLowerInvariant();
            bool saveAsJpeg = (ext == ".jpg" || ext == ".jpeg");

            try
            {
                double[] dstX = new[] { 0.0, (double)outWidth, (double)outWidth, 0.0 };
                double[] dstY = new[] { 0.0, 0.0, (double)outHeight, (double)outHeight };
                double[] srcX = new[] { nwSrcX, neSrcX, seSrcX, swSrcX };
                double[] srcY = new[] { nwSrcY, neSrcY, seSrcY, swSrcY };

                double[] h = ComputeProjectiveHomography(dstX, dstY, srcX, srcY);
                if (h == null) return false;

                int srcW, srcH, srcStride;
                byte[] srcBytes;

                using (var srcBmp = new Bitmap(stitchedImagePath))
                {
                    srcW = srcBmp.Width;
                    srcH = srcBmp.Height;
                    if (srcW <= 0 || srcH <= 0) return false;

                    var srcRect = new Rectangle(0, 0, srcW, srcH);
                    BitmapData srcData = srcBmp.LockBits(srcRect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                    try
                    {
                        srcStride = Math.Abs(srcData.Stride);
                        srcBytes = new byte[srcStride * srcH];
                        Marshal.Copy(srcData.Scan0, srcBytes, 0, srcBytes.Length);
                    }
                    finally
                    {
                        srcBmp.UnlockBits(srcData);
                    }
                }

                double h0 = h[0], h1 = h[1], h2 = h[2];
                double h3 = h[3], h4 = h[4], h5 = h[5];
                double h6 = h[6], h7 = h[7];
                int maxSrcX = srcW - 1;
                int maxSrcY = srcH - 1;

                using (var outBmp = new Bitmap(outWidth, outHeight, PixelFormat.Format32bppArgb))
                {
                    var dstRect = new Rectangle(0, 0, outWidth, outHeight);
                    BitmapData dstData = outBmp.LockBits(dstRect, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                    try
                    {
                        int dstStride = Math.Abs(dstData.Stride);
                        byte[] dstBytes = new byte[dstStride * outHeight];
                        int rowsDone = 0;
                        int lastReportedPct = -1;
                        object pctLock = new object();

                        Parallel.For(0, outHeight, y =>
                        {
                            double v = y + 0.5;
                            double rowX = h1 * v + h2;
                            double rowY = h4 * v + h5;
                            double rowW = h7 * v + 1.0;
                            int dstRowOffset = y * dstStride;

                            for (int x = 0; x < outWidth; x++)
                            {
                                double u = x + 0.5;
                                double denom = h6 * u + rowW;
                                if (Math.Abs(denom) < 1e-12) continue;

                                double invDenom = 1.0 / denom;
                                double sx = (h0 * u + rowX) * invDenom - 0.5;
                                double sy = (h3 * u + rowY) * invDenom - 0.5;

                                if (sx < 0.0) sx = 0.0;
                                else if (sx > maxSrcX) sx = maxSrcX;
                                if (sy < 0.0) sy = 0.0;
                                else if (sy > maxSrcY) sy = maxSrcY;

                                int ix = (int)Math.Floor(sx);
                                int iy = (int)Math.Floor(sy);
                                double fx = sx - ix;
                                double fy = sy - iy;

                                // Catmull-Rom Bicubic weights (a = -0.5)
                                double wx0 = fx * ((-0.5 * fx + 1.0) * fx - 0.5);
                                double wx1 = fx * fx * (1.5 * fx - 2.5) + 1.0;
                                double wx2 = fx * ((-1.5 * fx + 2.0) * fx + 0.5);
                                double wx3 = fx * fx * (0.5 * fx - 0.5);

                                double wy0 = fy * ((-0.5 * fy + 1.0) * fy - 0.5);
                                double wy1 = fy * fy * (1.5 * fy - 2.5) + 1.0;
                                double wy2 = fy * ((-1.5 * fy + 2.0) * fy + 0.5);
                                double wy3 = fy * fy * (0.5 * fy - 0.5);

                                int cx0 = ClampInt(ix - 1, 0, maxSrcX) * 4;
                                int cx1 = ClampInt(ix, 0, maxSrcX) * 4;
                                int cx2 = ClampInt(ix + 1, 0, maxSrcX) * 4;
                                int cx3 = ClampInt(ix + 2, 0, maxSrcX) * 4;

                                int ry0 = ClampInt(iy - 1, 0, maxSrcY) * srcStride;
                                int ry1 = ClampInt(iy, 0, maxSrcY) * srcStride;
                                int ry2 = ClampInt(iy + 1, 0, maxSrcY) * srcStride;
                                int ry3 = ClampInt(iy + 2, 0, maxSrcY) * srcStride;

                                double sumB = 0.0, sumG = 0.0, sumR = 0.0, sumA = 0.0;

                                AccumulateCatmullRomRow(srcBytes, ry0, cx0, cx1, cx2, cx3, wx0, wx1, wx2, wx3, wy0, ref sumB, ref sumG, ref sumR, ref sumA);
                                AccumulateCatmullRomRow(srcBytes, ry1, cx0, cx1, cx2, cx3, wx0, wx1, wx2, wx3, wy1, ref sumB, ref sumG, ref sumR, ref sumA);
                                AccumulateCatmullRomRow(srcBytes, ry2, cx0, cx1, cx2, cx3, wx0, wx1, wx2, wx3, wy2, ref sumB, ref sumG, ref sumR, ref sumA);
                                AccumulateCatmullRomRow(srcBytes, ry3, cx0, cx1, cx2, cx3, wx0, wx1, wx2, wx3, wy3, ref sumB, ref sumG, ref sumR, ref sumA);

                                int dstIdx = dstRowOffset + x * 4;
                                dstBytes[dstIdx] = ClampToByte(sumB);
                                dstBytes[dstIdx + 1] = ClampToByte(sumG);
                                dstBytes[dstIdx + 2] = ClampToByte(sumR);
                                dstBytes[dstIdx + 3] = ClampToByte(sumA);
                            }

                            if (onWarpPercent != null)
                            {
                                int done = Interlocked.Increment(ref rowsDone);
                                int pct = (done * 100) / outHeight;
                                if (done == outHeight || pct - Volatile.Read(ref lastReportedPct) >= 3)
                                {
                                    bool shouldReport = false;
                                    lock (pctLock)
                                    {
                                        if (done == outHeight || pct - lastReportedPct >= 3)
                                        {
                                            if (pct > lastReportedPct)
                                            {
                                                lastReportedPct = pct;
                                                shouldReport = true;
                                            }
                                        }
                                    }
                                    if (shouldReport)
                                    {
                                        onWarpPercent.Invoke(Math.Min(100, Math.Max(0, pct)));
                                    }
                                }
                            }
                        });

                        Marshal.Copy(dstBytes, 0, dstData.Scan0, dstBytes.Length);
                    }
                    finally
                    {
                        outBmp.UnlockBits(dstData);
                    }

                    if (saveAsJpeg)
                    {
                        ImageCodecInfo jpgEncoder = null;
                        foreach (var codec in ImageCodecInfo.GetImageEncoders())
                        {
                            if (codec.FormatID == ImageFormat.Jpeg.Guid) { jpgEncoder = codec; break; }
                        }
                        if (jpgEncoder != null)
                        {
                            using (var ep = new EncoderParameters(1))
                            {
                                ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 95L);
                                outBmp.Save(outputImagePath, jpgEncoder, ep);
                            }
                        }
                        else
                        {
                            outBmp.Save(outputImagePath, ImageFormat.Jpeg);
                        }
                    }
                    else
                    {
                        outBmp.Save(outputImagePath, ImageFormat.Png);
                    }
                }

                return File.Exists(outputImagePath);
            }
            catch
            {
                return false;
            }
        }

        private static void AccumulateCatmullRomRow(
            byte[] srcBytes,
            int rowOffset,
            int cx0, int cx1, int cx2, int cx3,
            double wx0, double wx1, double wx2, double wx3,
            double wy,
            ref double sumB, ref double sumG, ref double sumR, ref double sumA)
        {
            int p0 = rowOffset + cx0;
            int p1 = rowOffset + cx1;
            int p2 = rowOffset + cx2;
            int p3 = rowOffset + cx3;

            double b = srcBytes[p0] * wx0 + srcBytes[p1] * wx1 + srcBytes[p2] * wx2 + srcBytes[p3] * wx3;
            double g = srcBytes[p0 + 1] * wx0 + srcBytes[p1 + 1] * wx1 + srcBytes[p2 + 1] * wx2 + srcBytes[p3 + 1] * wx3;
            double r = srcBytes[p0 + 2] * wx0 + srcBytes[p1 + 2] * wx1 + srcBytes[p2 + 2] * wx2 + srcBytes[p3 + 2] * wx3;
            double a = srcBytes[p0 + 3] * wx0 + srcBytes[p1 + 3] * wx1 + srcBytes[p2 + 3] * wx2 + srcBytes[p3 + 3] * wx3;

            sumB += b * wy;
            sumG += g * wy;
            sumR += r * wy;
            sumA += a * wy;
        }

        private static int ClampInt(int value, int min, int max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }

        private static byte ClampToByte(double value)
        {
            int v = (int)Math.Round(value);
            if (v < 0) return 0;
            if (v > 255) return 255;
            return (byte)v;
        }

        /// <summary>
        /// Giải hệ phương trình tuyến tính 8x8 bằng phương pháp khử Gauss có chọn phần tử trục (Partial Pivoting)
        /// để tìm ma trận biến đổi phối cảnh 3x3 (h0..h7, h8 = 1).
        /// </summary>
        private static double[] ComputeProjectiveHomography(double[] dstX, double[] dstY, double[] srcX, double[] srcY)
        {
            double[,] a = new double[8, 9];
            for (int i = 0; i < 4; i++)
            {
                double u = dstX[i];
                double v = dstY[i];
                double x = srcX[i];
                double y = srcY[i];

                int r1 = i * 2;
                a[r1, 0] = u;
                a[r1, 1] = v;
                a[r1, 2] = 1.0;
                a[r1, 6] = -u * x;
                a[r1, 7] = -v * x;
                a[r1, 8] = x;

                int r2 = r1 + 1;
                a[r2, 3] = u;
                a[r2, 4] = v;
                a[r2, 5] = 1.0;
                a[r2, 6] = -u * y;
                a[r2, 7] = -v * y;
                a[r2, 8] = y;
            }

            for (int col = 0; col < 8; col++)
            {
                int pivotRow = col;
                double maxAbs = Math.Abs(a[col, col]);
                for (int row = col + 1; row < 8; row++)
                {
                    double val = Math.Abs(a[row, col]);
                    if (val > maxAbs)
                    {
                        maxAbs = val;
                        pivotRow = row;
                    }
                }

                if (maxAbs < 1e-12) return null;

                if (pivotRow != col)
                {
                    for (int k = col; k < 9; k++)
                    {
                        double tmp = a[col, k];
                        a[col, k] = a[pivotRow, k];
                        a[pivotRow, k] = tmp;
                    }
                }

                double pivot = a[col, col];
                for (int row = col + 1; row < 8; row++)
                {
                    double factor = a[row, col] / pivot;
                    if (factor == 0.0) continue;
                    a[row, col] = 0.0;
                    for (int k = col + 1; k < 9; k++)
                    {
                        a[row, k] -= factor * a[col, k];
                    }
                }
            }

            double[] h = new double[8];
            for (int row = 7; row >= 0; row--)
            {
                double sum = a[row, 8];
                for (int k = row + 1; k < 8; k++)
                {
                    sum -= a[row, k] * h[k];
                }
                h[row] = sum / a[row, row];
            }

            return h;
        }

        /// <summary>
        /// Ghi file tọa độ World File (.jgw / .pgw / .tfw) chuẩn GIS / CAD đi kèm với ảnh bình đồ.
        /// </summary>
        public static string WriteWorldFile(
            string imagePath,
            double topLeftX,
            double topLeftY,
            double widthMeters,
            double heightMeters,
            int imgWidth = 0,
            int imgHeight = 0)
        {
            try
            {
                if (string.IsNullOrEmpty(imagePath) || !File.Exists(imagePath)) return null;

                if (imgWidth <= 0 || imgHeight <= 0)
                {
                    using (var fs = new FileStream(imagePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                    using (var img = Image.FromStream(fs, false, false))
                    {
                        imgWidth = img.Width;
                        imgHeight = img.Height;
                    }
                }

                if (imgWidth <= 0 || imgHeight <= 0) return null;

                double pixelSizeX = widthMeters / imgWidth;
                double pixelSizeY = -heightMeters / imgHeight;

                string ext = Path.GetExtension(imagePath).ToLowerInvariant();
                string worldExt = (ext == ".jpg" || ext == ".jpeg") ? ".jgw" : ((ext == ".tif" || ext == ".tiff") ? ".tfw" : ".pgw");
                string worldFilePath = Path.ChangeExtension(imagePath, worldExt);

                string[] lines = new string[]
                {
                    pixelSizeX.ToString("F8", CultureInfo.InvariantCulture),
                    "0.00000000",
                    "0.00000000",
                    pixelSizeY.ToString("F8", CultureInfo.InvariantCulture),
                    topLeftX.ToString("F4", CultureInfo.InvariantCulture),
                    topLeftY.ToString("F4", CultureInfo.InvariantCulture)
                };
                File.WriteAllLines(worldFilePath, lines);
                return worldFilePath;
            }
            catch
            {
                return null;
            }
        }
    }
}
