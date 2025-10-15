using OpenCvSharp;
using OpenCvSharp.WpfExtensions;
using System.Windows.Media.Imaging;

namespace QrCodeRepairTool
{
    public static class CvHelpers
    {
        public static BitmapSource? MatToBitmapSource(Mat? image)
        {
            if (image == null || image.Empty())
                return null;

            return BitmapSourceConverter.ToBitmapSource(image);
        }
    }
}