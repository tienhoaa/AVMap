using System;
using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using ImageMagick;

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

        public static async Task<string> StitchTilesToFileAsync(int minTileX, int maxTileX, int minTileY, int maxTileY, int zoom, string mapType)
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

                var tasks = new Task<(int x, int y, Bitmap bmp)>[tileCountX * tileCountY];
                int idx = 0;

                for (int ty = minTileY; ty <= maxTileY; ty++)
                {
                    for (int tx = minTileX; tx <= maxTileX; tx++)
                    {
                        int curX = tx;
                        int curY = ty;
                        tasks[idx++] = Task.Run(async () =>
                        {
                            var bmp = await DownloadTileAsync(curX, curY, zoom, mapType);
                            return (curX, curY, bmp);
                        });
                    }
                }

                var results = await Task.WhenAll(tasks).ConfigureAwait(false);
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
        /// Nắn phối cảnh 4 góc từ ảnh Web Mercator ghép sang hình chữ nhật phẳng VN-2000 với bộ lọc sắc nét Lanczos (Magick.NET).
        /// Có cơ chế fallback an toàn bằng GDI+ HighQualityBicubic nếu Magick.NET gặp lỗi môi trường.
        /// </summary>
        public static bool WarpMercatorToFlatVN2000(
            string stitchedImagePath,
            string outputImagePath,
            double nwSrcX, double nwSrcY,
            double neSrcX, double neSrcY,
            double seSrcX, double seSrcY,
            double swSrcX, double swSrcY,
            int outWidth,
            int outHeight)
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
                double[] controlPoints = new double[]
                {
                    nwSrcX, nwSrcY, 0.0, 0.0,
                    neSrcX, neSrcY, outWidth, 0.0,
                    seSrcX, seSrcY, outWidth, outHeight,
                    swSrcX, swSrcY, 0.0, outHeight
                };

                using (var img = new MagickImage(stitchedImagePath))
                {
                    img.FilterType = FilterType.Lanczos;
                    img.VirtualPixelMethod = VirtualPixelMethod.Edge;

                    var settings = new DistortSettings(DistortMethod.Perspective)
                    {
                        Viewport = new MagickGeometry(0, 0, (uint)outWidth, (uint)outHeight)
                    };
                    img.Distort(settings, controlPoints);
                    img.ResetPage();

                    if (saveAsJpeg)
                    {
                        img.Format = MagickFormat.Jpg;
                        img.Quality = 95;
                    }
                    else
                    {
                        img.Format = MagickFormat.Png;
                    }

                    img.Write(outputImagePath);
                }

                return File.Exists(outputImagePath);
            }
            catch
            {
                // Fallback an toàn bằng GDI+ nếu Magick.NET chưa sẵn sàng ở máy trạm
                try
                {
                    using (var srcBmp = new Bitmap(stitchedImagePath))
                    {
                        double minX = Math.Max(0, Math.Min(Math.Min(nwSrcX, swSrcX), Math.Min(neSrcX, seSrcX)));
                        double maxX = Math.Min(srcBmp.Width, Math.Max(Math.Max(nwSrcX, swSrcX), Math.Max(neSrcX, seSrcX)));
                        double minY = Math.Max(0, Math.Min(Math.Min(nwSrcY, neSrcY), Math.Min(swSrcY, seSrcY)));
                        double maxY = Math.Min(srcBmp.Height, Math.Max(Math.Max(nwSrcY, neSrcY), Math.Max(swSrcY, seSrcY)));

                        float cropW = (float)Math.Max(1.0, maxX - minX);
                        float cropH = (float)Math.Max(1.0, maxY - minY);

                        using (var outBmp = new Bitmap(outWidth, outHeight, PixelFormat.Format24bppRgb))
                        using (var g = Graphics.FromImage(outBmp))
                        {
                            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                            g.CompositingQuality = CompositingQuality.HighQuality;
                            g.SmoothingMode = SmoothingMode.HighQuality;

                            g.DrawImage(
                                srcBmp,
                                new RectangleF(0, 0, outWidth, outHeight),
                                new RectangleF((float)minX, (float)minY, cropW, cropH),
                                GraphicsUnit.Pixel);

                            SaveTileBitmapToCache(outBmp, outputImagePath, saveAsJpeg ? "jpg" : "png");
                        }
                    }

                    return File.Exists(outputImagePath);
                }
                catch
                {
                    return false;
                }
            }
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
                    try
                    {
                        var info = new MagickImageInfo(imagePath);
                        imgWidth = (int)info.Width;
                        imgHeight = (int)info.Height;
                    }
                    catch
                    {
                        using (var fs = new FileStream(imagePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                        using (var img = Image.FromStream(fs, false, false))
                        {
                            imgWidth = img.Width;
                            imgHeight = img.Height;
                        }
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
