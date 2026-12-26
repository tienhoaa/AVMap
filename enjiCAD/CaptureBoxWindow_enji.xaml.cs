using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Forms;
using Gssoft.Gscad.ApplicationServices;
using Gssoft.Gscad.DatabaseServices;
using Gssoft.Gscad.EditorInput;
using Gssoft.Gscad.Geometry;
using CadApp = Gssoft.Gscad.ApplicationServices.Application;

namespace AVMap.Enji
{
    public partial class CaptureBoxWindow_enji : Window
    {
        private readonly Document doc;
        private readonly ProvinceCrs crs;

        private double minX = 0;
        private double maxX = 0;
        private double minY = 0;
        private double maxY = 0;
        private bool hasArea = false;

        public CaptureBoxWindow_enji(Document document, ProvinceCrs activeCrs)
        {
            InitializeComponent();
            doc = document;
            crs = activeCrs;

            string defaultFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "AVMap_BinhDo");
            try
            {
                if (doc != null && !string.IsNullOrEmpty(doc.Database?.Filename) && File.Exists(doc.Database.Filename))
                {
                    defaultFolder = Path.Combine(Path.GetDirectoryName(doc.Database.Filename), "AVMap_BinhDo");
                }
            }
            catch { }

            if (!Directory.Exists(defaultFolder))
            {
                try { Directory.CreateDirectory(defaultFolder); } catch { }
            }
            txtSaveDirectory.Text = defaultFolder;

            foreach (ComboBoxItem item in cmbMapSource.Items)
            {
                if (item.Tag?.ToString() == GoogleTileClient.ActiveMapType)
                {
                    cmbMapSource.SelectedItem = item;
                    break;
                }
            }

            cmbMapSource.SelectionChanged += (s, e) => UpdateEstimatedOutput();
            cmbResolutionPreset.SelectionChanged += (s, e) => UpdateEstimatedOutput();

            LoadCurrentViewCoordinates();
        }

        private int GetSelectedTargetPixels()
        {
            if (cmbResolutionPreset?.SelectedItem is ComboBoxItem item &&
                int.TryParse(item.Tag?.ToString(), out int px))
            {
                return px;
            }
            return 3840;
        }

        private string GetSelectedMapType()
        {
            return (cmbMapSource?.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "y";
        }

        private void UpdateEstimatedOutput()
        {
            if (txtEstimatedOutput == null) return;
            if (!hasArea || (maxX - minX < 5) || (maxY - minY < 5))
            {
                txtEstimatedOutput.Text = "Dự kiến xuất: Chưa chọn vùng | Nắn phẳng 4 góc VN-2000 (+ World File)";
                return;
            }

            try
            {
                int targetPx = GetSelectedTargetPixels();
                string mapType = GetSelectedMapType();
                var est = CaptureService.EstimateCaptureOutput(minX, maxX, minY, maxY, crs, mapType, targetPx);
                txtEstimatedOutput.Text = $"Dự kiến xuất: {est.pixelWidth} × {est.pixelHeight} px • Zoom {est.zoom} ({est.tileCount} mảnh tile) • Nắn phẳng 4 góc VN-2000";
            }
            catch { }
        }

        private void LoadCurrentViewCoordinates()
        {
            if (doc == null) return;
            Editor ed = doc.Editor;
            try
            {
                double cx = 0, cy = 0, viewHeight = 0, screenW = 1920, screenH = 1080;
                try
                {
                    object scr = CadApp.GetSystemVariable("SCREENSIZE");
                    if (scr is Point2d sp) { screenW = Math.Max(100.0, sp.X); screenH = Math.Max(100.0, sp.Y); }
                    object vctr = CadApp.GetSystemVariable("VIEWCTR");
                    if (vctr is Point3d p3) { cx = p3.X; cy = p3.Y; }
                    else if (vctr is Point2d p2) { cx = p2.X; cy = p2.Y; }
                    viewHeight = Convert.ToDouble(CadApp.GetSystemVariable("VIEWSIZE"));
                }
                catch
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

                if (viewHeight > 5)
                {
                    double viewWidth = viewHeight * (screenW / screenH);
                    SetArea(cx - viewWidth / 2.0, cx + viewWidth / 2.0, cy - viewHeight / 2.0, cy + viewHeight / 2.0);
                }
            }
            catch { }
        }

        private void SetArea(double x1, double x2, double y1, double y2)
        {
            minX = Math.Min(x1, x2);
            maxX = Math.Max(x1, x2);
            minY = Math.Min(y1, y2);
            maxY = Math.Max(y1, y2);
            hasArea = true;

            double unitScale = (Math.Abs(minX) > 10000000 || Math.Abs(minY) > 10000000) ? 0.001 : 1.0;
            double widthMeters = (maxX - minX) * unitScale;
            double heightMeters = (maxY - minY) * unitScale;
            double areaSqM = widthMeters * heightMeters;
            double areaHa = areaSqM / 10000.0;

            txtCoord1.Text = $"Điểm 1 (Tây Nam): X={minX:F1}, Y={minY:F1}";
            txtCoord2.Text = $"Điểm 2 (Đông Bắc): X={maxX:F1}, Y={maxY:F1}";
            txtAreaDimensions.Text = $"Kích thước: Rộng {widthMeters:F1}m x Dài {heightMeters:F1}m | Diện tích: {areaSqM:N0} m² ({areaHa:F2} ha)";
            txtStatus.Text = "Đã xác định phạm vi quét. Hãy chọn độ phân giải và bấm Bắt đầu!";
            UpdateEstimatedOutput();
        }

        private void BtnPickArea_Click(object sender, RoutedEventArgs e)
        {
            if (doc == null) return;
            Editor ed = doc.Editor;

            this.Hide();
            try
            {
                using (doc.LockDocument())
                {
                    PromptPointOptions ppo = new PromptPointOptions("\n[AVMap enjiCAD - Quét Bình Đồ] Chọn điểm góc thứ 1 trên bản vẽ CAD: ");
                    PromptPointResult ppr1 = ed.GetPoint(ppo);
                    if (ppr1.Status == PromptStatus.OK)
                    {
                        PromptCornerOptions pco = new PromptCornerOptions("\n[AVMap enjiCAD - Quét Bình Đồ] Chọn điểm góc thứ 2 đối diện: ", ppr1.Value);
                        PromptPointResult ppr2 = ed.GetCorner(pco);
                        if (ppr2.Status == PromptStatus.OK)
                        {
                            SetArea(ppr1.Value.X, ppr2.Value.X, ppr1.Value.Y, ppr2.Value.Y);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                txtStatus.Text = $"Lỗi chọn điểm: {ex.Message}";
            }
            finally
            {
                this.Show();
                this.Activate();
            }
        }

        private void BtnUseCurrentView_Click(object sender, RoutedEventArgs e)
        {
            LoadCurrentViewCoordinates();
        }

        private void BtnBrowseFolder_Click(object sender, RoutedEventArgs e)
        {
            using (FolderBrowserDialog fbd = new FolderBrowserDialog())
            {
                fbd.Description = "Chọn thư mục lưu trữ ảnh bình đồ vệ tinh và file tọa độ:";
                if (Directory.Exists(txtSaveDirectory.Text))
                {
                    fbd.SelectedPath = txtSaveDirectory.Text;
                }
                if (fbd.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                {
                    txtSaveDirectory.Text = fbd.SelectedPath;
                }
            }
        }

        private async void BtnExecute_Click(object sender, RoutedEventArgs e)
        {
            if (!hasArea || (maxX - minX < 5) || (maxY - minY < 5))
            {
                System.Windows.MessageBox.Show("Vui lòng quét chọn 2 điểm trên bản vẽ CAD hoặc lấy theo khung nhìn trước khi xuất ảnh!", "AVMap enjiCAD - Thông báo", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            string saveDir = txtSaveDirectory.Text.Trim();
            if (string.IsNullOrEmpty(saveDir) || !Directory.Exists(saveDir))
            {
                try { Directory.CreateDirectory(saveDir); }
                catch
                {
                    System.Windows.MessageBox.Show("Thư mục lưu trữ không hợp lệ. Vui lòng chọn lại thư mục khác!", "AVMap enjiCAD - Lỗi", MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }
            }

            int targetPixels = GetSelectedTargetPixels();
            string mapType = GetSelectedMapType();
            bool doInsertCad = chkInsertCad.IsChecked == true;
            bool doExportWorld = chkExportWorldFile.IsChecked == true;

            btnExecute.IsEnabled = false;
            pnlProgress.Visibility = System.Windows.Visibility.Visible;
            pbProgress.IsIndeterminate = false;
            pbProgress.Minimum = 0;
            pbProgress.Maximum = 100;
            pbProgress.Value = 0;
            txtProgressPercent.Text = "0%";
            txtStatus.Text = $"Đang chuẩn bị tải bản đồ ({targetPixels} px)...";

            bool isProcessing = true;
            void UpdateProgress(int pct, string msg)
            {
                int clamped = Math.Max(0, Math.Min(100, pct));
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!isProcessing) return;
                    pbProgress.IsIndeterminate = false;
                    pbProgress.Value = clamped;
                    txtProgressPercent.Text = $"{clamped}%";
                    if (!string.IsNullOrEmpty(msg))
                    {
                        txtStatus.Text = msg;
                    }
                }));
            }

            try
            {
                var result = await Task.Run(() => CaptureService.ProcessCaptureArea(minX, maxX, minY, maxY, crs, mapType, targetPixels, saveDir, doExportWorld, onProgress: UpdateProgress));
                isProcessing = false;

                if (result == null || string.IsNullOrEmpty(result.ImagePath) || !File.Exists(result.ImagePath))
                {
                    pbProgress.IsIndeterminate = false;
                    pbProgress.Value = 0;
                    txtProgressPercent.Text = "0%";
                    txtStatus.Text = "Lỗi: Không thể tải hoặc ghép ảnh vệ tinh. Vui lòng kiểm tra lại kết nối mạng!";
                    System.Windows.MessageBox.Show("Không thể tải ảnh vệ tinh cho vùng đã chọn. Vui lòng thử lại!", "AVMap enjiCAD - Lỗi Mạng", MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }

                if (doInsertCad && doc != null)
                {
                    pbProgress.IsIndeterminate = false;
                    pbProgress.Value = 99;
                    txtProgressPercent.Text = "99%";
                    txtStatus.Text = "Đang chèn ảnh vào enjiCAD ModelSpace (High Quality)... 99%";
                    CaptureService.InsertCapturedImageToCad(doc, result.ImagePath, result.OriginX, result.OriginY, result.WidthMeters, result.HeightMeters);
                }

                pbProgress.IsIndeterminate = false;
                pbProgress.Value = 100;
                txtProgressPercent.Text = "100%";
                txtStatus.Text = $"✔ Hoàn tất 100% ({result.PixelWidth}×{result.PixelHeight} px)! Đã lưu: {Path.GetFileName(result.ImagePath)}";
                System.Windows.MessageBox.Show(
                    $"ĐÃ XUẤT ẢNH BÌNH ĐỒ SIÊU NÉT THÀNH CÔNG!\n\n" +
                    $"• Phạm vi thực tế: {result.PhysicalWidthMeters:F1}m × {result.PhysicalHeightMeters:F1}m\n" +
                    $"• Độ phân giải: {result.PixelWidth} × {result.PixelHeight} px (Zoom {result.ZoomLevel}, Nắn phẳng 4 góc VN-2000)\n" +
                    $"• Điểm đặt Tây Nam: X={result.OriginX:F2}, Y={result.OriginY:F2}\n" +
                    $"• File ảnh: {result.ImagePath}\n" +
                    (doExportWorld && !string.IsNullOrEmpty(result.WorldFilePath) ? $"• World file: {result.WorldFilePath}\n" : "") +
                    (doInsertCad ? $"• Đã chèn trực tiếp vào ModelSpace (Raster Quality: High)!" : ""),
                    "AVMap enjiCAD - Hoàn Thành",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);

                try
                {
                    this.DialogResult = true;
                }
                catch { }

                this.Close();
            }
            catch (Exception ex)
            {
                isProcessing = false;
                pbProgress.IsIndeterminate = false;
                pbProgress.Value = 0;
                txtProgressPercent.Text = "0%";
                txtStatus.Text = $"Lỗi: {ex.Message}";
                System.Windows.MessageBox.Show($"Đã xảy ra lỗi trong quá trình xử lý: {ex.Message}", "AVMap enjiCAD - Lỗi", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                isProcessing = false;
                btnExecute.IsEnabled = true;
            }
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            this.Close();
        }
    }
}
