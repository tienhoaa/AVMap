using System;
using System.IO;
using System.Threading.Tasks;
using Gssoft.Gscad.ApplicationServices;
using Gssoft.Gscad.DatabaseServices;
using Gssoft.Gscad.Geometry;
using Gssoft.Gscad.EditorInput;
using Gssoft.Gscad.Colors;
using CadApp = Gssoft.Gscad.ApplicationServices.Application;

namespace AVMap.Enji
{
    public class CaptureResult
    {
        public string ImagePath { get; set; }
        public string WorldFilePath { get; set; }
        public double OriginX { get; set; }
        public double OriginY { get; set; }
        public double WidthMeters { get; set; }
        public double HeightMeters { get; set; }
        public double PhysicalWidthMeters { get; set; }
        public double PhysicalHeightMeters { get; set; }
        public int PixelWidth { get; set; }
        public int PixelHeight { get; set; }
        public int ZoomLevel { get; set; }
    }

    public static class CaptureService
    {
        /// <summary>
        /// Mở hộp thoại UI hiện đại Quét Vùng Bình Đồ Vệ Tinh cho enjiCAD
        /// </summary>
        public static void OpenCaptureBoxDialog(Document doc)
        {
            if (doc == null) return;
            ProvinceCrs crs = CrsManager.EnsureCrsSelected(doc);
            if (crs == null)
            {
                doc.Editor.WriteMessage("\n[AVMap enjiCAD] Bắt buộc phải chọn Hệ tọa độ VN-2000 trước khi quét bình đồ vị trí.");
                return;
            }

            var win = new CaptureBoxWindow_enji(doc, crs);
            CadApp.ShowModalWindow(win);
        }

        public static void CaptureCurrentView(Document doc)
        {
            if (doc == null) return;
            Editor ed = doc.Editor;

            ProvinceCrs crs = CrsManager.EnsureCrsSelected(doc);
            if (crs == null)
            {
                ed.WriteMessage("\n[AVMap enjiCAD] Chưa chọn Hệ tọa độ VN-2000! Không thể chụp ảnh.");
                return;
            }

            double cx = 0, cy = 0;
            double viewHeight = 0;
            double screenW = 1920, screenH = 1080;

            try
            {
                using (ViewTableRecord view = ed.GetCurrentView())
                {
                    cx = view.CenterPoint.X;
                    cy = view.CenterPoint.Y;
                    viewHeight = view.Height;
                    if (view.Width > 0)
                    {
                        screenW = view.Width;
                        screenH = view.Height;
                    }
                }
            }
            catch
            {
                object vctr = CadApp.GetSystemVariable("VIEWCTR");
                if (vctr is Point3d p3) { cx = p3.X; cy = p3.Y; }
                else if (vctr is Point2d p2) { cx = p2.X; cy = p2.Y; }
                viewHeight = (double)CadApp.GetSystemVariable("VIEWSIZE");

                object scr = CadApp.GetSystemVariable("SCREENSIZE");
                if (scr is Point2d sp) { screenW = sp.X; screenH = sp.Y; }
            }

            if (viewHeight <= 0) return;

            double viewWidth = viewHeight * (screenW / screenH);
            double minX = cx - viewWidth / 2.0;
            double maxX = cx + viewWidth / 2.0;
            double minY = cy - viewHeight / 2.0;
            double maxY = cy + viewHeight / 2.0;

            CaptureAreaSync(doc, minX, maxX, minY, maxY, crs, "BinhDo_KhungNhin");
        }

        public static void CaptureWindowArea(Document doc)
        {
            if (doc == null) return;
            Editor ed = doc.Editor;

            ProvinceCrs crs = CrsManager.EnsureCrsSelected(doc);
            if (crs == null)
            {
                ed.WriteMessage("\n[AVMap enjiCAD] Bắt buộc phải chọn Hệ tọa độ VN-2000 trước khi làm bình đồ vị trí.");
                return;
            }

            PromptPointOptions ppo1 = new PromptPointOptions("\n[AVMap enjiCAD - Bình Đồ Vị Trí] Chọn góc thứ nhất của vùng cần chụp: ");
            PromptPointResult ppr1 = ed.GetPoint(ppo1);
            if (ppr1.Status != PromptStatus.OK) return;

            PromptCornerOptions pco = new PromptCornerOptions("\n[AVMap enjiCAD - Bình Đồ Vị Trí] Chọn góc đối diện bao quanh khu đất / tuyến đường: ", ppr1.Value);
            PromptPointResult ppr2 = ed.GetCorner(pco);
            if (ppr2.Status != PromptStatus.OK) return;

            Point3d pt1 = ppr1.Value;
            Point3d pt2 = ppr2.Value;

            double minX = Math.Min(pt1.X, pt2.X);
            double maxX = Math.Max(pt1.X, pt2.X);
            double minY = Math.Min(pt1.Y, pt2.Y);
            double maxY = Math.Max(pt1.Y, pt2.Y);

            CaptureAreaSync(doc, minX, maxX, minY, maxY, crs, "BinhDo_ViTri");
        }

        private static void CaptureAreaSync(Document doc, double minX, double maxX, double minY, double maxY, ProvinceCrs crs, string filePrefix)
        {
            Editor ed = doc.Editor;
            double unitScale = (Math.Abs(minX) > 10000000 || Math.Abs(minY) > 10000000) ? 0.001 : 1.0;
            double widthMeters = Math.Abs(maxX - minX) * unitScale;
            double heightMeters = Math.Abs(maxY - minY) * unitScale;

            if (widthMeters <= 5 || heightMeters <= 5)
            {
                ed.WriteMessage("\n[AVMap enjiCAD] Vùng chọn quá nhỏ (dưới 5m).");
                return;
            }

            ed.WriteMessage($"\n[AVMap enjiCAD] Đang khởi tạo bình đồ 4K: Rộng {widthMeters:F0}m x Cao {heightMeters:F0}m...");

            string dwgDir = null;
            try
            {
                if (!string.IsNullOrEmpty(doc.Database?.Filename))
                {
                    dwgDir = Path.GetDirectoryName(doc.Database.Filename);
                }
            }
            catch { }

            if (string.IsNullOrEmpty(dwgDir) || !Directory.Exists(dwgDir))
            {
                dwgDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "AVMap_BinhDo");
            }
            else
            {
                dwgDir = Path.Combine(dwgDir, "AVMap_BinhDo");
            }

            try
            {
                if (!Directory.Exists(dwgDir)) Directory.CreateDirectory(dwgDir);
            }
            catch
            {
                dwgDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "AVMap_BinhDo");
                if (!Directory.Exists(dwgDir)) Directory.CreateDirectory(dwgDir);
            }

            string mapType = GoogleTileClient.ActiveMapType;
            if (string.IsNullOrEmpty(mapType) || mapType.Contains("svv"))
            {
                mapType = "y";
            }

            CaptureResult result = null;
            try
            {
                result = ProcessCaptureArea(minX, maxX, minY, maxY, crs, mapType, 3840, dwgDir, true, filePrefix);
            }
            catch (Exception ex)
            {
                ed.WriteMessage($"\n[AVMap enjiCAD] Lỗi khi tải hoặc nắn ảnh: {ex.Message}");
                return;
            }

            if (result == null || string.IsNullOrEmpty(result.ImagePath) || !File.Exists(result.ImagePath))
            {
                ed.WriteMessage("\n[AVMap enjiCAD] Không thể tải dữ liệu ảnh vệ tinh. Vui lòng kiểm tra lại kết nối mạng.");
                return;
            }

            InsertPermanentRasterImage(doc, result.ImagePath, result.OriginX, result.OriginY, result.WidthMeters, result.HeightMeters);

            ed.WriteMessage($"\n[AVMap enjiCAD] ✔ HOÀN TẤT BÌNH ĐỒ VỊ TRÍ ({result.PixelWidth}x{result.PixelHeight} px, Zoom {result.ZoomLevel}, Nắn phẳng 4 góc VN-2000)!");
            ed.WriteMessage($"\n• Tọa độ gốc Tây Nam: X={result.OriginX:F2}, Y={result.OriginY:F2}");
            ed.WriteMessage($"\n• Kích thước: Rộng {result.PhysicalWidthMeters:F1}m x Cao {result.PhysicalHeightMeters:F1}m");
            ed.WriteMessage($"\n• File ảnh đã lưu tại: {result.ImagePath}");
            if (!string.IsNullOrEmpty(result.WorldFilePath))
            {
                ed.WriteMessage($"\n• World file: {result.WorldFilePath}");
            }
            ed.WriteMessage("\n• Ảnh đã được chèn vào ModelSpace (Layer: AVMAP_BINH_DO, Raster Quality: High).\n");
        }

        public static (int pixelWidth, int pixelHeight, int zoom, int tileCount) EstimateCaptureOutput(
            double minX, double maxX, double minY, double maxY,
            ProvinceCrs crs, string mapType, int targetPixels)
        {
            double unitScale = (Math.Abs(minX) > 10000000 || Math.Abs(minY) > 10000000) ? 0.001 : 1.0;
            double minX_m = Math.Min(minX, maxX) * unitScale;
            double maxX_m = Math.Max(minX, maxX) * unitScale;
            double minY_m = Math.Min(minY, maxY) * unitScale;
            double maxY_m = Math.Max(minY, maxY) * unitScale;

            double widthMeters = Math.Max(1.0, maxX_m - minX_m);
            double heightMeters = Math.Max(1.0, maxY_m - minY_m);

            int safeTargetPixels = Math.Max(512, Math.Min(10240, targetPixels));
            int outWidth, outHeight;
            if (widthMeters >= heightMeters)
            {
                outWidth = safeTargetPixels;
                outHeight = Math.Max(64, (int)Math.Round(safeTargetPixels * (heightMeters / widthMeters)));
            }
            else
            {
                outHeight = safeTargetPixels;
                outWidth = Math.Max(64, (int)Math.Round(safeTargetPixels * (widthMeters / heightMeters)));
            }

            if (crs == null) return (outWidth, outHeight, 18, 0);

            var ptSW = VN2000Transform.VN2000ToWGS84(minX_m, minY_m, crs.CentralMeridian, crs.ScaleFactor);
            var ptSE = VN2000Transform.VN2000ToWGS84(maxX_m, minY_m, crs.CentralMeridian, crs.ScaleFactor);
            var ptNE = VN2000Transform.VN2000ToWGS84(maxX_m, maxY_m, crs.CentralMeridian, crs.ScaleFactor);
            var ptNW = VN2000Transform.VN2000ToWGS84(minX_m, maxY_m, crs.CentralMeridian, crs.ScaleFactor);
            double centerLat = (ptSW.Latitude + ptSE.Latitude + ptNE.Latitude + ptNW.Latitude) / 4.0;

            int maxAllowedZoom = (mapType == "opentopo") ? 17 : 21;
            int zoom = GoogleTileClient.CalculateOptimalZoomForTargetPixels(widthMeters, heightMeters, centerLat, safeTargetPixels, 5, maxAllowedZoom);

            ComputeTileBoundsFor4Corners(ptSW, ptSE, ptNE, ptNW, ref zoom, out int minTX, out int maxTX, out int minTY, out int maxTY);
            int tileCount = (maxTX - minTX + 1) * (maxTY - minTY + 1);
            return (outWidth, outHeight, zoom, tileCount);
        }

        private static void ComputeTileBoundsFor4Corners(
            LatLonPoint ptSW, LatLonPoint ptSE, LatLonPoint ptNE, LatLonPoint ptNW,
            ref int zoom, out int minTX, out int maxTX, out int minTY, out int maxTY)
        {
            while (true)
            {
                var tSW = VN2000Transform.LatLonToTile(ptSW.Latitude, ptSW.Longitude, zoom);
                var tSE = VN2000Transform.LatLonToTile(ptSE.Latitude, ptSE.Longitude, zoom);
                var tNE = VN2000Transform.LatLonToTile(ptNE.Latitude, ptNE.Longitude, zoom);
                var tNW = VN2000Transform.LatLonToTile(ptNW.Latitude, ptNW.Longitude, zoom);

                minTX = Math.Min(Math.Min(tSW.tileX, tSE.tileX), Math.Min(tNE.tileX, tNW.tileX));
                maxTX = Math.Max(Math.Max(tSW.tileX, tSE.tileX), Math.Max(tNE.tileX, tNW.tileX));
                minTY = Math.Min(Math.Min(tSW.tileY, tSE.tileY), Math.Min(tNE.tileY, tNW.tileY));
                maxTY = Math.Max(Math.Max(tSW.tileY, tSE.tileY), Math.Max(tNE.tileY, tNW.tileY));

                int countX = maxTX - minTX + 1;
                int countY = maxTY - minTY + 1;
                if ((countX <= 44 && countY <= 44 && countX * countY <= 1500) || zoom <= 5)
                {
                    break;
                }
                zoom--;
            }
        }

        public static CaptureResult ProcessCaptureArea(
            double minX, double maxX, double minY, double maxY,
            ProvinceCrs crs, string mapType, int targetPixels,
            string saveDir, bool exportWorldFile, string filePrefix = "BinhDo_VN2000",
            Action<int, string> onProgress = null)
        {
            if (crs == null) return null;
            if (string.IsNullOrEmpty(mapType) || mapType.Contains("svv")) mapType = "y";

            double unitScale = (Math.Abs(minX) > 10000000 || Math.Abs(minY) > 10000000) ? 0.001 : 1.0;
            double minX_m = Math.Min(minX, maxX) * unitScale;
            double maxX_m = Math.Max(minX, maxX) * unitScale;
            double minY_m = Math.Min(minY, maxY) * unitScale;
            double maxY_m = Math.Max(minY, maxY) * unitScale;

            double widthMeters = maxX_m - minX_m;
            double heightMeters = maxY_m - minY_m;
            if (widthMeters <= 1.0 || heightMeters <= 1.0) return null;

            int safeTargetPixels = Math.Max(512, Math.Min(10240, targetPixels));
            int outWidth, outHeight;
            if (widthMeters >= heightMeters)
            {
                outWidth = safeTargetPixels;
                outHeight = Math.Max(64, (int)Math.Round(safeTargetPixels * (heightMeters / widthMeters)));
            }
            else
            {
                outHeight = safeTargetPixels;
                outWidth = Math.Max(64, (int)Math.Round(safeTargetPixels * (widthMeters / heightMeters)));
            }

            var ptSW = VN2000Transform.VN2000ToWGS84(minX_m, minY_m, crs.CentralMeridian, crs.ScaleFactor);
            var ptSE = VN2000Transform.VN2000ToWGS84(maxX_m, minY_m, crs.CentralMeridian, crs.ScaleFactor);
            var ptNE = VN2000Transform.VN2000ToWGS84(maxX_m, maxY_m, crs.CentralMeridian, crs.ScaleFactor);
            var ptNW = VN2000Transform.VN2000ToWGS84(minX_m, maxY_m, crs.CentralMeridian, crs.ScaleFactor);
            double centerLat = (ptSW.Latitude + ptSE.Latitude + ptNE.Latitude + ptNW.Latitude) / 4.0;

            int maxAllowedZoom = (mapType == "opentopo") ? 17 : 21;
            int zoom = GoogleTileClient.CalculateOptimalZoomForTargetPixels(widthMeters, heightMeters, centerLat, safeTargetPixels, 5, maxAllowedZoom);

            ComputeTileBoundsFor4Corners(ptSW, ptSE, ptNE, ptNW, ref zoom, out int minTX, out int maxTX, out int minTY, out int maxTY);

            int totalTiles = (maxTX - minTX + 1) * (maxTY - minTY + 1);
            onProgress?.Invoke(0, $"Đang tải mảnh bản đồ... 0% (0/{totalTiles} mảnh)");

            int lastTilePct = -1;
            object tileProgressLock = new object();

            string stitchedTemp = GoogleTileClient.StitchTilesToFileAsync(
                minTX, maxTX, minTY, maxTY, zoom, mapType,
                (done, total) =>
                {
                    if (onProgress == null) return;
                    int pct = total > 0 ? Math.Min(80, (int)Math.Round(done * 80.0 / total)) : 80;
                    bool shouldReport = false;
                    lock (tileProgressLock)
                    {
                        if (done == total || total <= 100 || pct > lastTilePct)
                        {
                            lastTilePct = pct;
                            shouldReport = true;
                        }
                    }
                    if (shouldReport)
                    {
                        onProgress.Invoke(pct, $"Đang tải mảnh bản đồ... {pct}% ({done}/{total} mảnh)");
                    }
                },
                () => onProgress?.Invoke(82, "Đang ghép ảnh gốc... 82%")
            ).GetAwaiter().GetResult();

            if (string.IsNullOrEmpty(stitchedTemp) || !File.Exists(stitchedTemp))
            {
                return null;
            }

            try
            {
                if (!Directory.Exists(saveDir)) Directory.CreateDirectory(saveDir);

                var pxNW = GoogleTileClient.LatLonToWorldPixel(ptNW.Latitude, ptNW.Longitude, zoom);
                var pxNE = GoogleTileClient.LatLonToWorldPixel(ptNE.Latitude, ptNE.Longitude, zoom);
                var pxSE = GoogleTileClient.LatLonToWorldPixel(ptSE.Latitude, ptSE.Longitude, zoom);
                var pxSW = GoogleTileClient.LatLonToWorldPixel(ptSW.Latitude, ptSW.Longitude, zoom);

                double offsetX = minTX * 256.0;
                double offsetY = minTY * 256.0;

                bool usePng = (mapType == "osm" || mapType == "opentopo" || mapType == "cyclosm");
                string outExt = usePng ? ".png" : ".jpg";
                string finalImgPath = Path.Combine(saveDir, $"{filePrefix}_{DateTime.Now:yyyyMMdd_HHmmss}{outExt}");

                onProgress?.Invoke(84, "Đang nắn phẳng 4 góc VN-2000... 84%");

                bool warped = GoogleTileClient.WarpMercatorToFlatVN2000(
                    stitchedTemp,
                    finalImgPath,
                    pxNW.px - offsetX, pxNW.py - offsetY,
                    pxNE.px - offsetX, pxNE.py - offsetY,
                    pxSE.px - offsetX, pxSE.py - offsetY,
                    pxSW.px - offsetX, pxSW.py - offsetY,
                    outWidth,
                    outHeight,
                    warpPct =>
                    {
                        if (onProgress == null) return;
                        int pct = Math.Min(97, 84 + (int)Math.Round(warpPct * 13.0 / 100.0));
                        onProgress.Invoke(pct, $"Đang nắn phẳng 4 góc VN-2000... {pct}%");
                    });

                if (!warped || !File.Exists(finalImgPath))
                {
                    return null;
                }

                string worldFilePath = null;
                if (exportWorldFile)
                {
                    onProgress?.Invoke(98, "Đang xuất file tọa độ World File... 98%");
                    worldFilePath = GoogleTileClient.WriteWorldFile(finalImgPath, minX_m, maxY_m, widthMeters, heightMeters, outWidth, outHeight);
                }
                else
                {
                    onProgress?.Invoke(98, "Đang hoàn tất dữ liệu ảnh... 98%");
                }

                return new CaptureResult
                {
                    ImagePath = finalImgPath,
                    WorldFilePath = worldFilePath,
                    OriginX = minX_m / unitScale,
                    OriginY = minY_m / unitScale,
                    WidthMeters = widthMeters / unitScale,
                    HeightMeters = heightMeters / unitScale,
                    PhysicalWidthMeters = widthMeters,
                    PhysicalHeightMeters = heightMeters,
                    PixelWidth = outWidth,
                    PixelHeight = outHeight,
                    ZoomLevel = zoom
                };
            }
            finally
            {
                try { if (File.Exists(stitchedTemp)) File.Delete(stitchedTemp); } catch { }
            }
        }

        public static void CreateWorldFile(string imagePath, double topLeftX, double topLeftY, double widthMeters, double heightMeters)
        {
            GoogleTileClient.WriteWorldFile(imagePath, topLeftX, topLeftY, widthMeters, heightMeters);
        }

        public static void InsertCapturedImageToCad(Document doc, string imgPath, double originX, double originY, double cadWidth, double cadHeight)
        {
            InsertPermanentRasterImage(doc, imgPath, originX, originY, cadWidth, cadHeight);
        }

        private static void InsertPermanentRasterImage(Document doc, string imgPath, double originX, double originY, double cadWidth, double cadHeight)
        {
            Database db = doc.Database;
            const string layerName = "AVMAP_BINH_DO";

            using (doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                if (!lt.Has(layerName))
                {
                    lt.UpgradeOpen();
                    LayerTableRecord ltr = new LayerTableRecord
                    {
                        Name = layerName,
                        Color = Color.FromColorIndex(ColorMethod.ByAci, 7),
                        IsOff = false,
                        IsFrozen = false,
                        IsLocked = false,
                        IsPlottable = true
                    };
                    lt.Add(ltr);
                    tr.AddNewlyCreatedDBObject(ltr, true);
                }
                else
                {
                    LayerTableRecord ltr = (LayerTableRecord)tr.GetObject(lt[layerName], OpenMode.ForWrite);
                    ltr.IsOff = false;
                    ltr.IsFrozen = false;
                }

                ObjectId imgDictId = RasterImageDef.GetImageDictionary(db);
                if (imgDictId.IsNull)
                {
                    imgDictId = RasterImageDef.CreateImageDictionary(db);
                }

                DBDictionary imgDict = (DBDictionary)tr.GetObject(imgDictId, OpenMode.ForWrite);
                string defName = Path.GetFileNameWithoutExtension(imgPath) + "_" + DateTime.Now.Ticks;

                RasterImageDef imgDef = new RasterImageDef();
                imgDef.SourceFileName = imgPath;
                imgDef.Load();

                ObjectId defId = imgDict.SetAt(defName, imgDef);
                tr.AddNewlyCreatedDBObject(imgDef, true);

                BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                BlockTableRecord btr = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);

                RasterImage img = new RasterImage();
                img.ImageDefId = defId;
                img.Layer = layerName;

                ObjectId imgId = btr.AppendEntity(img);
                tr.AddNewlyCreatedDBObject(img, true);

                RasterImage.EnableReactors(true);
                try { img.AssociateRasterDef(imgDef); } catch { }

                Vector3d uVector = new Vector3d(cadWidth, 0, 0);
                Vector3d vVector = new Vector3d(0, cadHeight, 0);
                Point3d originPoint = new Point3d(originX, originY, 0);

                img.Orientation = new CoordinateSystem3d(originPoint, uVector, vVector);
                img.ShowImage = true;
                img.ImageTransparency = false;
                img.SetClipBoundaryToWholeImage();

                if (!btr.DrawOrderTableId.IsNull && btr.DrawOrderTableId.IsValid)
                {
                    try
                    {
                        DrawOrderTable dot = (DrawOrderTable)tr.GetObject(btr.DrawOrderTableId, OpenMode.ForWrite);
                        ObjectIdCollection ids = new ObjectIdCollection { imgId };
                        dot.MoveToBottom(ids);
                    }
                    catch { }
                }

                // Đặt chất lượng hiển thị ảnh Raster của bản vẽ lên High
                try
                {
                    DBDictionary nod = (DBDictionary)tr.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForRead);
                    const string imageVarsKey = "ACAD_IMAGE_VARS";
                    if (nod.Contains(imageVarsKey))
                    {
                        ObjectId varsId = nod.GetAt(imageVarsKey);
                        if (varsId.IsValid && !varsId.IsErased)
                        {
                            if (tr.GetObject(varsId, OpenMode.ForWrite) is RasterVariables rv && rv.ImageQuality != ImageQuality.High)
                            {
                                rv.ImageQuality = ImageQuality.High;
                            }
                        }
                    }
                    else
                    {
                        nod.UpgradeOpen();
                        RasterVariables rv = new RasterVariables
                        {
                            ImageQuality = ImageQuality.High
                        };
                        nod.SetAt(imageVarsKey, rv);
                        tr.AddNewlyCreatedDBObject(rv, true);
                    }
                }
                catch { }

                tr.Commit();
            }

            try { doc.Editor.UpdateScreen(); } catch { }
        }
    }
}
