using Microsoft.Win32;
using OpenCvSharp;
using OpenCvSharp.WpfExtensions;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using WpfPoint = System.Windows.Point;

namespace QrCodeRepairTool
{
    public class ProjectData
    {
        public int QrVersion { get; set; }
        public byte[]? CorrectedImageBytes { get; set; }
        public byte[]? EnhancedImageBytes { get; set; }
    }

    public partial class MainWindow : System.Windows.Window
    {
        private Mat? _originalImage, _correctedImage, _enhancedImage, _standardizedImage;
        private List<Point2f> _cornerPoints = new List<Point2f>();
        private Stack<Mat> _historyStack = new Stack<Mat>();
        private Stack<Mat> _redoStack = new Stack<Mat>();
        private const int MasterModuleSize = 20;

        // 用于存储预先创建的十字星线条
        private readonly Dictionary<Canvas, List<Line>> _cursorCrosshairs = new Dictionary<Canvas, List<Line>>();

        public MainWindow()
        {
            InitializeComponent();
            InitializeUI();
            SetupHotKeys();
            this.Title = "QR Code Repair Tool v2.1";
        }

        private void InitializeUI()
        {
            for (int i = 1; i <= 40; i++)
            {
                VersionComboBox.Items.Add(i);
                TrialVersionComboBox.Items.Add(i); // [新增] 填充探测版本的下拉框
            }
            VersionComboBox.SelectedIndex = 2;
            TrialVersionComboBox.SelectedIndex = 2; // [新增] 默认为版本3

            // [新增] 初始时禁用探测网格功能
            ShowTrialGridCheckBox.IsEnabled = false;
            TrialVersionComboBox.IsEnabled = false;

            // 预创建光标
            CreateCursorCrosshairs();
        }

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            UpdateGridSizeDisplay();
            UpdateTrialGridSizeDisplay(); // [新增] 更新探测网格的尺寸显示
        }

        private void SetupHotKeys()
        {
            RoutedCommand undoCommand = new RoutedCommand();
            undoCommand.InputGestures.Add(new KeyGesture(Key.Z, ModifierKeys.Control));
            CommandBindings.Add(new CommandBinding(undoCommand, Undo_Click));
            RoutedCommand redoCommand = new RoutedCommand();
            redoCommand.InputGestures.Add(new KeyGesture(Key.Y, ModifierKeys.Control));
            CommandBindings.Add(new CommandBinding(redoCommand, Redo_Click));
        }

        #region --- 核心图像处理 ---

        private Mat? EnhanceQrCode(Mat image)
        {
            if (image == null || image.Empty()) return null;
            Mat gray = image.CvtColor(ColorConversionCodes.BGR2GRAY);
            Cv2.Normalize(gray, gray, 0, 255, NormTypes.MinMax);
            Mat enhanced = new Mat();
            Cv2.AdaptiveThreshold(gray, enhanced, 255, AdaptiveThresholdTypes.GaussianC, ThresholdTypes.Binary, 15, 2);
            return enhanced.CvtColor(ColorConversionCodes.GRAY2BGR);
        }

        private Mat? CorrectPerspective(Mat image, IEnumerable<Point2f> points)
        {
            var pointList = points.ToList();
            if (pointList.Count != 4) return null;
            var topLeft = pointList.OrderBy(p => p.X + p.Y).First();
            var bottomRight = pointList.OrderByDescending(p => p.X + p.Y).First();
            var topRight = pointList.OrderBy(p => p.Y - p.X).First();
            var bottomLeft = pointList.OrderByDescending(p => p.Y - p.X).First();
            var srcPoints = new List<Point2f> { topLeft, topRight, bottomRight, bottomLeft };
            float width1 = (float)Point2f.Distance(bottomRight, bottomLeft);
            float width2 = (float)Point2f.Distance(topRight, topLeft);
            float maxWidth = Math.Max(width1, width2);
            float height1 = (float)Point2f.Distance(topRight, bottomRight);
            float height2 = (float)Point2f.Distance(topLeft, bottomLeft);
            float maxHeight = Math.Max(height1, height2);
            var dstPoints = new List<Point2f> { new Point2f(0, 0), new Point2f(maxWidth - 1, 0), new Point2f(maxWidth - 1, maxHeight - 1), new Point2f(0, maxHeight - 1) };
            Mat matrix = Cv2.GetPerspectiveTransform(srcPoints, dstPoints);
            Mat result = new Mat();
            Cv2.WarpPerspective(image, result, matrix, new OpenCvSharp.Size(maxWidth, maxHeight));
            return result;
        }

        private Mat? StandardizeQrCode(Mat image, int version)
        {
            if (image == null || image.Empty()) return null;
            int gridSize = 21 + (version - 1) * 4;
            Mat gray = image.CvtColor(ColorConversionCodes.BGR2GRAY);
            Mat standardized = new Mat(gray.Size(), MatType.CV_8UC1, Scalar.White);

            var xCoords = CalculateGridCoords(gray.Width, gridSize);
            var yCoords = CalculateGridCoords(gray.Height, gridSize);

            for (int y = 0; y < gridSize; y++)
            {
                for (int x = 0; x < gridSize; x++)
                {
                    var rect = new OpenCvSharp.Rect(xCoords[x], yCoords[y], xCoords[x + 1] - xCoords[x], yCoords[y + 1] - yCoords[y]);
                    Mat roi = new Mat(gray, rect);
                    if (Cv2.Mean(roi).Val0 < (255 * (1 - (ThresholdSlider.Value / 100.0))))
                    {
                        Cv2.Rectangle(standardized, rect, Scalar.Black, -1);
                    }
                }
            }
            return standardized.CvtColor(ColorConversionCodes.GRAY2BGR);
        }

        #endregion

        #region --- UI 更新 ---

        private List<int> CalculateGridCoords(double dimension, int gridSize)
        {
            var coords = new List<int>();
            for (int i = 0; i <= gridSize; i++) { coords.Add((int)Math.Round(dimension * i / gridSize)); }
            return coords;
        }

        private void UpdateAllPanels()
        {
            UpdateOriginalPanel();
            UpdateEnhancedPanel();
            UpdateStandardizedPanel();
        }

        private void UpdateOriginalPanel()
        {
            Mat? imageToShow = _correctedImage ?? _originalImage;
            OriginalPanelImage.Source = CvHelpers.MatToBitmapSource(imageToShow);
            OriginalPanelLabel.Text = _correctedImage != null ? "修正后的图片" : "原始图片预览";
        }

        private void UpdateEnhancedPanel()
        {
            EnhancedCanvas.Children.Clear();
            if (_enhancedImage != null)
            {
                EnhancedCanvas.Children.Add(new System.Windows.Controls.Image { Source = CvHelpers.MatToBitmapSource(_enhancedImage), Width = EnhancedCanvas.Width, Height = EnhancedCanvas.Height });
                DrawGridLines(EnhancedCanvas);
            }
        }

        private void UpdateStandardizedPanel()
        {
            StandardizedCanvas.Children.Clear();
            if (_enhancedImage != null && VersionComboBox.SelectedItem != null)
            {
                int version = (int)VersionComboBox.SelectedItem;
                _standardizedImage = StandardizeQrCode(_enhancedImage, version);
                if (_standardizedImage != null)
                {
                    StandardizedCanvas.Children.Add(new System.Windows.Controls.Image { Source = CvHelpers.MatToBitmapSource(_standardizedImage), Width = StandardizedCanvas.Width, Height = StandardizedCanvas.Height });
                    DrawGridLines(StandardizedCanvas);
                }
            }
        }

        private void DrawGridLines(Canvas canvas)
        {
            if (VersionComboBox.SelectedItem == null || canvas.ActualWidth <= 0) return;
            int version = (int)VersionComboBox.SelectedItem;
            int gridSize = 21 + (version - 1) * 4;
            if (gridSize <= 0) return;

            var xCoords = CalculateGridCoords(canvas.ActualWidth, gridSize);
            var yCoords = CalculateGridCoords(canvas.ActualHeight, gridSize);

            for (int i = 1; i < gridSize; i++)
            {
                var vertLine = new Line { X1 = xCoords[i], Y1 = 0, X2 = xCoords[i], Y2 = canvas.Height, Stroke = Brushes.Red, StrokeThickness = 0.5 };
                var horzLine = new Line { X1 = 0, Y1 = yCoords[i], X2 = canvas.Width, Y2 = yCoords[i], Stroke = Brushes.Red, StrokeThickness = 0.5 };
                canvas.Children.Add(vertLine);
                canvas.Children.Add(horzLine);
            }
        }

        private void ResetAndRefresh(string status)
        {
            _correctedImage = null;
            _enhancedImage = null;
            _standardizedImage = null;
            _cornerPoints.Clear();
            _historyStack.Clear();
            _redoStack.Clear();
            StatusTextBlock.Text = status;
            VersionComboBox.IsEnabled = true;

            // [修改] 禁用并重置辅助网格功能
            ShowTrialGridCheckBox.IsEnabled = false;
            TrialVersionComboBox.IsEnabled = false;

            UpdateAllPanels(); // 更新面板会清除图像
            DrawTrialGrid();   // 调用绘制方法来清除残留的网格线
        }

        private void UpdateGridSizeDisplay()
        {
            if (VersionComboBox.SelectedItem == null) return;
            int version = (int)VersionComboBox.SelectedItem;
            int gridSize = 21 + (version - 1) * 4;
            GridSizeTextBlock.Text = $"{gridSize} x {gridSize}";
        }
        #endregion

        #region --- [新增] 辅助网格逻辑 ---

        private void ShowTrialGrid_CheckedChanged(object sender, RoutedEventArgs e)
        {
            if (this.IsLoaded)
            {
                DrawTrialGrid();
            }
        }

        private void TrialVersionComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (this.IsLoaded)
            {
                UpdateTrialGridSizeDisplay();
                DrawTrialGrid();
            }
        }

        private void UpdateTrialGridSizeDisplay()
        {
            if (TrialVersionComboBox.SelectedItem == null) return;
            int version = (int)TrialVersionComboBox.SelectedItem;
            int gridSize = 21 + (version - 1) * 4;
            TrialGridSizeTextBlock.Text = $"{gridSize} x {gridSize}";
        }

        private void DrawTrialGrid()
        {
            // 步骤1：清除之前绘制的辅助网格线
            for (int i = OriginalCanvasOverlay.Children.Count - 1; i >= 0; i--)
            {
                if (OriginalCanvasOverlay.Children[i] is Line line && "trial_grid_line".Equals(line.Tag))
                {
                    OriginalCanvasOverlay.Children.RemoveAt(i);
                }
            }

            // 步骤2：如果复选框未选中或没有校正图，则直接返回
            if (ShowTrialGridCheckBox.IsChecked != true || _correctedImage == null)
            {
                return;
            }

            if (TrialVersionComboBox.SelectedItem == null || OriginalCanvasOverlay.ActualWidth <= 0) return;

            int version = (int)TrialVersionComboBox.SelectedItem;
            int gridSize = 21 + (version - 1) * 4;
            if (gridSize <= 0) return;

            // 这里已经正确使用了 ActualWidth 和 ActualHeight
            var xCoords = CalculateGridCoords(OriginalCanvasOverlay.ActualWidth, gridSize);
            var yCoords = CalculateGridCoords(OriginalCanvasOverlay.ActualHeight, gridSize);

            // 步骤3：绘制新的绿色虚线网格
            for (int i = 1; i < gridSize; i++)
            {
                var vertLine = new Line
                {
                    X1 = xCoords[i],
                    Y1 = 0,
                    X2 = xCoords[i],
                    Y2 = OriginalCanvasOverlay.ActualHeight, // [已修正] 使用 ActualHeight 获取实际渲染高度
                    Stroke = Brushes.LawnGreen, // 绿色
                    StrokeThickness = 1,
                    StrokeDashArray = new DoubleCollection { 4, 2 }, // 虚线
                    Tag = "trial_grid_line" // 设置Tag，方便清除
                };
                var horzLine = new Line
                {
                    X1 = 0,
                    Y1 = yCoords[i],
                    X2 = OriginalCanvasOverlay.ActualWidth, // [已修正] 使用 ActualWidth 获取实际渲染宽度
                    Y2 = yCoords[i],
                    Stroke = Brushes.LawnGreen, // 绿色
                    StrokeThickness = 1,
                    StrokeDashArray = new DoubleCollection { 4, 2 }, // 虚线
                    Tag = "trial_grid_line" // 设置Tag，方便清除
                };
                OriginalCanvasOverlay.Children.Add(vertLine);
                OriginalCanvasOverlay.Children.Add(horzLine);
            }
        }

        #endregion

        #region --- 鼠标同步逻辑 ---

        private void CreateCursorCrosshairs()
        {
            var canvases = new[] { OriginalCanvasOverlay, EnhancedCanvas, StandardizedCanvas };
            foreach (var canvas in canvases)
            {
                if (canvas == null) continue;
                var lines = new List<Line>();
                var vertOutline = new Line { Stroke = Brushes.Black, StrokeThickness = 3, Opacity = 0.5, Visibility = Visibility.Collapsed, Tag = "cursor" };
                var horzOutline = new Line { Stroke = Brushes.Black, StrokeThickness = 3, Opacity = 0.5, Visibility = Visibility.Collapsed, Tag = "cursor" };
                var vertLine = new Line { Stroke = Brushes.Yellow, StrokeThickness = 3, Visibility = Visibility.Collapsed, Tag = "cursor" };
                var horzLine = new Line { Stroke = Brushes.Yellow, StrokeThickness = 3, Visibility = Visibility.Collapsed, Tag = "cursor" };
                canvas.Children.Add(vertOutline);
                canvas.Children.Add(horzOutline);
                canvas.Children.Add(vertLine);
                canvas.Children.Add(horzLine);
                lines.AddRange(new[] { vertOutline, horzOutline, vertLine, horzLine });
                _cursorCrosshairs.Add(canvas, lines);
            }
        }

        private void UpdateCursorVisuals(WpfPoint center, Canvas activePanel)
        {
            double crossSize = 12;
            foreach (var kvp in _cursorCrosshairs)
            {
                Canvas canvas = kvp.Key;
                List<Line> lines = kvp.Value;
                if (canvas == activePanel)
                {
                    foreach (var line in lines) line.Visibility = Visibility.Collapsed;
                }
                else
                {
                    Line vertOutline = lines[0]; Line horzOutline = lines[1];
                    Line vertLine = lines[2]; Line horzLine = lines[3];
                    vertOutline.Y1 = vertLine.Y1 = center.Y - crossSize;
                    vertOutline.Y2 = vertLine.Y2 = center.Y + crossSize;
                    vertOutline.X1 = vertLine.X1 = vertOutline.X2 = vertLine.X2 = center.X;
                    horzOutline.X1 = horzLine.X1 = center.X - crossSize;
                    horzOutline.X2 = horzLine.X2 = center.X + crossSize;
                    horzOutline.Y1 = horzLine.Y1 = horzOutline.Y2 = horzLine.Y2 = center.Y;
                    foreach (var line in lines) line.Visibility = Visibility.Visible;
                }
            }
        }

        private void Panel_MouseMove(object sender, MouseEventArgs e)
        {
            if (_enhancedImage == null || VersionComboBox.SelectedItem == null) return;
            var panel = sender as Canvas;
            if (panel == null) return;
            WpfPoint pos = e.GetPosition(panel);
            int version = (int)VersionComboBox.SelectedItem;
            int gridSize = 21 + (version - 1) * 4;
            var canvasXCoords = CalculateGridCoords(panel.ActualWidth, gridSize);
            var canvasYCoords = CalculateGridCoords(panel.ActualHeight, gridSize);
            int gridX = -1, gridY = -1;
            for (int i = 0; i < canvasXCoords.Count - 1; i++) { if (pos.X >= canvasXCoords[i] && pos.X < canvasXCoords[i + 1]) { gridX = i; break; } }
            for (int i = 0; i < canvasYCoords.Count - 1; i++) { if (pos.Y >= canvasYCoords[i] && pos.Y < canvasYCoords[i + 1]) { gridY = i; break; } }
            if (gridX == -1 || gridY == -1) { Panel_MouseLeave(null, null); return; }
            double centerX = (canvasXCoords[gridX] + canvasXCoords[gridX + 1]) / 2.0;
            double centerY = (canvasYCoords[gridY] + canvasYCoords[gridY + 1]) / 2.0;
            UpdateCursorVisuals(new WpfPoint(centerX, centerY), panel);
        }

        private void Panel_MouseLeave(object? sender, MouseEventArgs? e)
        {
            foreach (var kvp in _cursorCrosshairs)
            {
                foreach (var line in kvp.Value) { line.Visibility = Visibility.Collapsed; }
            }
        }
        #endregion

        #region --- 事件處理 ---
        private void LoadImage_Click(object sender, RoutedEventArgs e)
        {
            OpenFileDialog openFileDialog = new OpenFileDialog { Filter = "Image Files|*.png;*.jpg;*.jpeg;*.bmp|All Files|*.*" };
            if (openFileDialog.ShowDialog() == true)
            {
                _originalImage = new Mat(openFileDialog.FileName);
                ResetAndRefresh("提示: 图片已加载。");
            }
        }

        private void VersionComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (this.IsLoaded == false) return;
            UpdateGridSizeDisplay();
            UpdateAllPanels();
        }

        private void RotateLeft_Click(object sender, RoutedEventArgs e) => RotateImage(RotateFlags.Rotate90Counterclockwise);
        private void RotateRight_Click(object sender, RoutedEventArgs e) => RotateImage(RotateFlags.Rotate90Clockwise);

        private void RotateImage(RotateFlags flag)
        {
            if (_originalImage == null) return;
            Cv2.Rotate(_originalImage, _originalImage, flag);
            ResetAndRefresh("提示: 图片已旋转。");
        }

        private void SelectCorners_Click(object sender, RoutedEventArgs e)
        {
            if (_originalImage == null) return;
            VersionComboBox.IsEnabled = true;
            _cornerPoints.Clear();
            string windowName = "全屏定位 | 左键选点 | 右键撤销 | Enter确认 | Esc退出";
            Cv2.NamedWindow(windowName, WindowFlags.Normal);
            Cv2.SetWindowProperty(windowName, WindowPropertyFlags.Fullscreen, 1);
            MouseCallback callback = (ev, x, y, flags, userdata) =>
            {
                if (ev == MouseEventTypes.LButtonDown && _cornerPoints.Count < 4) { _cornerPoints.Add(new Point2f(x, y)); }
                else if (ev == MouseEventTypes.RButtonDown && _cornerPoints.Any()) { _cornerPoints.RemoveAt(_cornerPoints.Count - 1); }
            };
            Cv2.SetMouseCallback(windowName, callback);
            while (true)
            {
                Mat display = _originalImage.Clone();
                for (int i = 0; i < _cornerPoints.Count; i++)
                {
                    var point = (OpenCvSharp.Point)_cornerPoints[i];
                    int crossSize = 5;  // 十字星的总半径
                    int thickness = 1;
                    int gapSize = 1;    // 中间空心区域的半径，您可以根据喜好调整这个值

                    // --- 用下面四行代码替换原来的两行 Cv2.Line ---
                    // 上半部分竖线
                    Cv2.Line(display, new OpenCvSharp.Point(point.X, point.Y - crossSize), new OpenCvSharp.Point(point.X, point.Y - gapSize), Scalar.Red, thickness);
                    // 下半部分竖线
                    Cv2.Line(display, new OpenCvSharp.Point(point.X, point.Y + gapSize), new OpenCvSharp.Point(point.X, point.Y + crossSize), Scalar.Red, thickness);
                    // 左半部分横线
                    Cv2.Line(display, new OpenCvSharp.Point(point.X - crossSize, point.Y), new OpenCvSharp.Point(point.X - gapSize, point.Y), Scalar.Red, thickness);
                    // 右半部分横线
                    Cv2.Line(display, new OpenCvSharp.Point(point.X + gapSize, point.Y), new OpenCvSharp.Point(point.X + crossSize, point.Y), Scalar.Red, thickness);

                    // 这行代码在中心画了一个很小的绿色圆点，起到定位作用。如果您不想要它，可以注释掉或删除这一行。
                    //Cv2.Circle(display, point, 2, Scalar.Lime, -1);

                    Cv2.PutText(display, (i + 1).ToString(), new OpenCvSharp.Point(point.X + 10, point.Y - 10), HersheyFonts.HersheySimplex, 0.8, Scalar.Lime, 2);
                }
                Cv2.PutText(display, $"Point 4 Corner ({_cornerPoints.Count}/4)", new OpenCvSharp.Point(20, 40), HersheyFonts.HersheySimplex, 1, Scalar.Lime, 2);
                if (_cornerPoints.Count == 4) Cv2.PutText(display, "Press [Enter] Confirm, Press [Esc] Quit", new OpenCvSharp.Point(20, 80), HersheyFonts.HersheySimplex, 1, Scalar.Yellow, 2);
                Cv2.ImShow(windowName, display);
                int key = Cv2.WaitKey(1);
                if (key == 27) break;
                if (key == 13 && _cornerPoints.Count == 4)
                {
                    _historyStack.Clear(); _redoStack.Clear();
                    Mat? correctedTemp = CorrectPerspective(_originalImage, _cornerPoints);
                    if (correctedTemp == null) break;
                    int version = (int)VersionComboBox.SelectedItem;
                    int gridSize = 21 + (version - 1) * 4;
                    int masterSize = gridSize * MasterModuleSize;
                    _correctedImage = correctedTemp.Resize(new OpenCvSharp.Size(masterSize, masterSize), 0, 0, InterpolationFlags.Nearest);
                    _enhancedImage = EnhanceQrCode(_correctedImage);
                    if (_enhancedImage != null) _historyStack.Push(_enhancedImage.Clone());
                    UpdateAllPanels();
                    StatusTextBlock.Text = "修正增强完成！";
                    VersionComboBox.IsEnabled = false;

                    // [修改] 启用辅助网格功能并绘制初始网格

                    ShowTrialGridCheckBox.IsEnabled = true;
                    TrialVersionComboBox.IsEnabled = true;
                    ShowTrialGridCheckBox.IsChecked = true;
                    DrawTrialGrid();

                    break;
                }
                Thread.Sleep(30);
            }
            Cv2.DestroyAllWindows();
        }

        private void EditorPanel_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) { HandlePixelEdit(sender as Canvas, e, true); }
        private void EditorPanel_MouseRightButtonDown(object sender, MouseButtonEventArgs e) { HandlePixelEdit(sender as Canvas, e, false); }

        private void HandlePixelEdit(Canvas? panel, MouseButtonEventArgs e, bool isLeftClick)
        {
            if (panel == null || _enhancedImage == null || VersionComboBox.SelectedItem == null) return;
            _historyStack.Push(_enhancedImage.Clone());
            _redoStack.Clear();
            WpfPoint pos = e.GetPosition(panel);
            int version = (int)VersionComboBox.SelectedItem;
            int gridSize = 21 + (version - 1) * 4;
            var canvasXCoords = CalculateGridCoords(panel.ActualWidth, gridSize);
            var canvasYCoords = CalculateGridCoords(panel.ActualHeight, gridSize);
            int gridX = -1, gridY = -1;
            for (int i = 0; i < canvasXCoords.Count - 1; i++) { if (pos.X >= canvasXCoords[i] && pos.X < canvasXCoords[i + 1]) { gridX = i; break; } }
            for (int i = 0; i < canvasYCoords.Count - 1; i++) { if (pos.Y >= canvasYCoords[i] && pos.Y < canvasYCoords[i + 1]) { gridY = i; break; } }
            if (gridX == -1) gridX = gridSize - 1;
            if (gridY == -1) gridY = gridSize - 1;
            int moduleImageSize = _enhancedImage.Width / gridSize;
            var rect = new OpenCvSharp.Rect(gridX * moduleImageSize, gridY * moduleImageSize, moduleImageSize, moduleImageSize);
            Scalar color = isLeftClick ? Scalar.Black : Scalar.White;
            Cv2.Rectangle(_enhancedImage, rect, color, -1);
            UpdateAllPanels();
        }

        private void ThresholdSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (this.IsLoaded) UpdateStandardizedPanel();
        }

        private void Undo_Click(object sender, RoutedEventArgs e)
        {
            if (_historyStack.Count <= 1) return;
            _redoStack.Push(_historyStack.Pop());
            _enhancedImage = _historyStack.Peek().Clone();
            UpdateAllPanels();
            StatusTextBlock.Text = "提示: 已撤销。";
        }

        private void Redo_Click(object sender, RoutedEventArgs e)
        {
            if (_redoStack.Count == 0) return;
            _enhancedImage = _redoStack.Pop();
            _historyStack.Push(_enhancedImage.Clone());
            UpdateAllPanels();
            StatusTextBlock.Text = "提示: 已重做。";
        }

        private void SaveImage(Mat? image, string title)
        {
            if (image == null || image.Empty()) { MessageBox.Show("沒有可保存的图片。"); return; }
            SaveFileDialog sfd = new SaveFileDialog { Filter = "PNG Image|*.png", Title = title };
            if (sfd.ShowDialog() == true) { image.SaveImage(sfd.FileName); MessageBox.Show($"图片已保存到:\n{sfd.FileName}"); }
        }

        private void SaveCorrectedColorImage_Click(object sender, RoutedEventArgs e) => SaveImage(_correctedImage, "保存彩色图");
        private void SaveEnhancedImage_Click(object sender, RoutedEventArgs e) => SaveImage(_enhancedImage, "保存精修图");
        private void SaveStandardizedImage_Click(object sender, RoutedEventArgs e) => SaveImage(_standardizedImage, "保存最终结果");

        private void SaveProject_Click(object sender, RoutedEventArgs e)
        {
            if (_correctedImage == null || _enhancedImage == null) { MessageBox.Show("没有可保存的项目数据。"); return; }
            SaveFileDialog sfd = new SaveFileDialog { Filter = "QR Project|*.qrp", Title = "保存项目" };
            if (sfd.ShowDialog() == true)
            {
                try
                {
                    var projectData = new ProjectData
                    {
                        QrVersion = (int)VersionComboBox.SelectedItem,
                        CorrectedImageBytes = _correctedImage.ToBytes(".png"),
                        EnhancedImageBytes = _enhancedImage.ToBytes(".png")
                    };
                    string jsonString = JsonSerializer.Serialize(projectData);
                    File.WriteAllText(sfd.FileName, jsonString);
                    StatusTextBlock.Text = $"项目已保存到: {sfd.FileName}";
                    MessageBox.Show("项目保存成功！");
                }
                catch (Exception ex) { MessageBox.Show($"保存项目失败: {ex.Message}"); }
            }
        }

        private void LoadProject_Click(object sender, RoutedEventArgs e)
        {
            OpenFileDialog ofd = new OpenFileDialog { Filter = "QR Project|*.qrp", Title = "加载项目" };
            if (ofd.ShowDialog() == true)
            {
                try
                {
                    string jsonString = File.ReadAllText(ofd.FileName);
                    var projectData = JsonSerializer.Deserialize<ProjectData>(jsonString);
                    if (projectData == null) { throw new Exception("项目文件格式无效。"); }
                    _historyStack.Clear(); _redoStack.Clear();
                    _originalImage = null;
                    if (projectData.CorrectedImageBytes != null)
                        _correctedImage = Mat.FromImageData(projectData.CorrectedImageBytes, ImreadModes.Color);
                    if (projectData.EnhancedImageBytes != null)
                        _enhancedImage = Mat.FromImageData(projectData.EnhancedImageBytes, ImreadModes.Color);
                    VersionComboBox.SelectedItem = projectData.QrVersion;
                    if (_enhancedImage != null) _historyStack.Push(_enhancedImage.Clone());
                    UpdateGridSizeDisplay();
                    UpdateAllPanels();
                    VersionComboBox.IsEnabled = false;
                    StatusTextBlock.Text = $"项目已从 {ofd.FileName} 加载";
                    MessageBox.Show("项目加载成功！");
                }
                catch (Exception ex) { MessageBox.Show($"加载项目失败: {ex.Message}"); }
            }
        }

        private bool PrepareForPatternDrawing(out int version, out int gridSize)
        {
            version = 0; gridSize = 0;
            if (_enhancedImage == null || VersionComboBox.SelectedItem == null)
            {
                MessageBox.Show("请先加载图片并完成角点定位。", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
                return false;
            }
            _historyStack.Push(_enhancedImage.Clone());
            _redoStack.Clear();
            version = (int)VersionComboBox.SelectedItem;
            gridSize = 21 + (version - 1) * 4;
            return true;
        }

        private void DrawPositionPatterns_Click(object sender, RoutedEventArgs e)
        {
            if (!PrepareForPatternDrawing(out _, out int gridSize) || _enhancedImage == null) return;
            var drawer = new QrPatternDrawer();
            drawer.DrawPositionPatterns(_enhancedImage, gridSize);
            UpdateAllPanels();
            StatusTextBlock.Text = "已自动绘制定位符。";
        }

        private void DrawSeparators_Click(object sender, RoutedEventArgs e)
        {
            if (!PrepareForPatternDrawing(out _, out int gridSize) || _enhancedImage == null) return;
            var drawer = new QrPatternDrawer();
            drawer.DrawSeparators(_enhancedImage, gridSize);
            UpdateAllPanels();
            StatusTextBlock.Text = "已自动绘制分隔符。";
        }

        private void DrawTimingPatterns_Click(object sender, RoutedEventArgs e)
        {
            if (!PrepareForPatternDrawing(out _, out int gridSize) || _enhancedImage == null) return;
            var drawer = new QrPatternDrawer();
            drawer.DrawTimingPatterns(_enhancedImage, gridSize);
            UpdateAllPanels();
            StatusTextBlock.Text = "已自动绘制时序线。";
        }

        private void DrawAlignmentPatterns_Click(object sender, RoutedEventArgs e)
        {
            if (!PrepareForPatternDrawing(out int version, out int gridSize) || _enhancedImage == null) return;
            var drawer = new QrPatternDrawer();
            drawer.DrawAlignmentPatterns(_enhancedImage, version, gridSize);
            UpdateAllPanels();
            StatusTextBlock.Text = "已自动绘制对齐符。";
        }
        #endregion ///////ssssssss
    }
}