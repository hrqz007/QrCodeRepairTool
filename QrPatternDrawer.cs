using OpenCvSharp;
using System.Collections.Generic;
using System.Linq;

namespace QrCodeRepairTool
{
    public class QrPatternDrawer
    {
        private static readonly Dictionary<int, int[]> AlignmentPatternTable = new Dictionary<int, int[]>
        {
            { 1, new int[] { } }, { 2, new int[] { 6, 18 } }, { 3, new int[] { 6, 22 } }, { 4, new int[] { 6, 26 } }, { 5, new int[] { 6, 30 } }, { 6, new int[] { 6, 34 } }, { 7, new int[] { 6, 22, 38 } }, { 8, new int[] { 6, 24, 42 } }, { 9, new int[] { 6, 26, 46 } }, { 10, new int[] { 6, 28, 50 } }, { 11, new int[] { 6, 30, 54 } }, { 12, new int[] { 6, 32, 58 } }, { 13, new int[] { 6, 34, 62 } }, { 14, new int[] { 6, 26, 46, 66 } }, { 15, new int[] { 6, 26, 48, 70 } }, { 16, new int[] { 6, 26, 50, 74 } }, { 17, new int[] { 6, 30, 54, 78 } }, { 18, new int[] { 6, 30, 56, 82 } }, { 19, new int[] { 6, 30, 58, 86 } }, { 20, new int[] { 6, 34, 62, 90 } }, { 21, new int[] { 6, 28, 50, 72, 94 } }, { 22, new int[] { 6, 26, 50, 74, 98 } }, { 23, new int[] { 6, 30, 54, 78, 102 } }, { 24, new int[] { 6, 28, 54, 80, 106 } }, { 25, new int[] { 6, 32, 58, 84, 110 } }, { 26, new int[] { 6, 30, 58, 86, 114 } }, { 27, new int[] { 6, 34, 62, 90, 118 } }, { 28, new int[] { 6, 26, 50, 74, 98, 122 } }, { 29, new int[] { 6, 30, 54, 78, 102, 126 } }, { 30, new int[] { 6, 26, 52, 78, 104, 130 } }, { 31, new int[] { 6, 30, 56, 82, 108, 134 } }, { 32, new int[] { 6, 34, 60, 86, 112, 138 } }, { 33, new int[] { 6, 30, 58, 86, 114, 142 } }, { 34, new int[] { 6, 34, 62, 90, 118, 146 } }, { 35, new int[] { 6, 30, 54, 78, 102, 126, 150 } }, { 36, new int[] { 6, 24, 50, 76, 102, 128, 154 } }, { 37, new int[] { 6, 28, 54, 80, 106, 132, 158 } }, { 38, new int[] { 6, 32, 58, 84, 110, 136, 162 } }, { 39, new int[] { 6, 26, 54, 82, 110, 138, 166 } }, { 40, new int[] { 6, 30, 58, 86, 114, 142, 170 } }
        };

        private List<int> _xCoords = new();
        private List<int> _yCoords = new();
        private int _gridSize;

        private void DrawModule(Mat image, int x, int y, Scalar color)
        {
            if (x < 0 || x >= _gridSize || y < 0 || y >= _gridSize) return;
            var rect = new Rect(_xCoords[x], _yCoords[y], _xCoords[x + 1] - _xCoords[x], _yCoords[y + 1] - _yCoords[y]);
            Cv2.Rectangle(image, rect, color, -1);
        }

        private void InitializeCoords(Mat image, int gridSize)
        {
            _gridSize = gridSize;
            _xCoords = new List<int>();
            _yCoords = new List<int>();
            for (int i = 0; i <= gridSize; i++)
            {
                _xCoords.Add((int)(image.Width * i / (double)gridSize));
                _yCoords.Add((int)(image.Height * i / (double)gridSize));
            }
        }

        public void DrawPositionPatterns(Mat image, int gridSize)
        {
            InitializeCoords(image, gridSize);
            int[] corners = { 0, gridSize - 7 };
            foreach (int startY in corners)
            {
                foreach (int startX in corners)
                {
                    if (startX > 0 && startY > 0) continue;
                    for (int y = 0; y < 7; y++) for (int x = 0; x < 7; x++) DrawModule(image, startX + x, startY + y, Scalar.Black);
                    for (int y = 1; y < 6; y++) for (int x = 1; x < 6; x++) DrawModule(image, startX + x, startY + y, Scalar.White);
                    for (int y = 2; y < 5; y++) for (int x = 2; x < 5; x++) DrawModule(image, startX + x, startY + y, Scalar.Black);
                }
            }
        }

        public void DrawSeparators(Mat image, int gridSize)
        {
            InitializeCoords(image, gridSize);
            for (int i = 0; i < 8; i++)
            {
                DrawModule(image, i, 7, Scalar.White);
                DrawModule(image, 7, i, Scalar.White);
            }
            for (int i = 0; i < 8; i++)
            {
                DrawModule(image, gridSize - 1 - i, 7, Scalar.White);
                DrawModule(image, gridSize - 8, i, Scalar.White);
            }
            for (int i = 0; i < 8; i++)
            {
                DrawModule(image, i, gridSize - 8, Scalar.White);
                DrawModule(image, 7, gridSize - 1 - i, Scalar.White);
            }
        }

        public void DrawTimingPatterns(Mat image, int gridSize)
        {
            InitializeCoords(image, gridSize);
            for (int i = 8; i < gridSize - 8; i++)
            {
                Scalar color = (i % 2 == 0) ? Scalar.Black : Scalar.White;
                DrawModule(image, i, 6, color);
                DrawModule(image, 6, i, color);
            }
        }

        public void DrawAlignmentPatterns(Mat image, int version, int gridSize)
        {
            if (version < 2) return;
            InitializeCoords(image, gridSize);
            int[] centerCoords = AlignmentPatternTable[version];
            foreach (int centerY in centerCoords)
            {
                foreach (int centerX in centerCoords)
                {
                    if ((centerX < 8 && centerY < 8) || (centerX > gridSize - 9 && centerY < 8) || (centerX < 8 && centerY > gridSize - 9))
                    {
                        continue;
                    }
                    for (int y = -2; y <= 2; y++) for (int x = -2; x <= 2; x++) DrawModule(image, centerX + x, centerY + y, Scalar.Black);
                    for (int y = -1; y <= 1; y++) for (int x = -1; x <= 1; x++) DrawModule(image, centerX + x, centerY + y, Scalar.White);
                    DrawModule(image, centerX, centerY, Scalar.Black);
                }
            }
        }
    }
}