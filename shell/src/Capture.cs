using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

namespace GamePet
{
    /// <summary>One captured frame plus what it came from.</summary>
    internal sealed class Shot
    {
        public byte[] Jpeg;
        public int Width;
        public int Height;
        public string Title = string.Empty;
        public string Process = string.Empty;
        public IntPtr Hwnd = IntPtr.Zero;
        public bool Blank;
        public string Problem = string.Empty;
    }

    internal static class Capture
    {
        /// <summary>
        /// Grab one window with <c>PrintWindow</c>, which asks the window to draw
        /// itself into our bitmap and therefore still works while another window
        /// covers it — the pet can sit on top of the game and still see it.
        /// </summary>
        public static Shot OfWindow(IntPtr hwnd, int maxEdge, int quality)
        {
            Shot shot = new Shot();
            shot.Hwnd = hwnd;
            shot.Title = Native.WindowTitle(hwnd);
            shot.Process = Native.ProcessName(Native.WindowProcessId(hwnd));

            if (hwnd == IntPtr.Zero || !Native.IsWindow(hwnd))
            {
                shot.Problem = "没有找到目标窗口";
                return shot;
            }
            if (Native.IsIconic(hwnd))
            {
                shot.Problem = "目标窗口最小化了，先把它还原再截";
                return shot;
            }

            RECT rect;
            if (!Native.GetWindowRect(hwnd, out rect))
            {
                shot.Problem = "读不到窗口尺寸";
                return shot;
            }
            int width = rect.Width;
            int height = rect.Height;
            if (width <= 0 || height <= 0)
            {
                shot.Problem = "窗口尺寸是 0";
                return shot;
            }

            Bitmap frame = null;
            try
            {
                // 24bpp on purpose: GDI does not write an alpha channel, so a
                // 32bpp surface would claim every pixel is transparent and the
                // downscale below would composite nothing but black.
                frame = new Bitmap(width, height, PixelFormat.Format24bppRgb);
                bool drawn = false;
                using (Graphics graphics = Graphics.FromImage(frame))
                {
                    IntPtr hdc = graphics.GetHdc();
                    try
                    {
                        drawn = Native.PrintWindow(hwnd, hdc, Native.PW_RENDERFULLCONTENT);
                        if (!drawn) drawn = Native.PrintWindow(hwnd, hdc, 0);
                        if (!drawn) drawn = CopyFromWindow(hwnd, hdc, width, height);
                    }
                    finally
                    {
                        graphics.ReleaseHdc(hdc);
                    }
                }
                if (!drawn)
                {
                    shot.Problem = "这个窗口不响应 PrintWindow，也不允许后台截屏";
                    return shot;
                }

                if (LooksBlank(frame) && CopyFromScreen(frame, rect))
                {
                    Log.Write("capture: PrintWindow came back blank, read the window off the screen instead");
                }

                shot.Blank = LooksBlank(frame);
                Bitmap scaled = Downscale(frame, maxEdge, out width, out height);
                Log.Write("capture: scaled brightness=" + Brightness(scaled) + " size=" + width + "x" + height);
                try
                {
                    shot.Jpeg = EncodeJpeg(scaled, quality);
                    shot.Width = scaled.Width;
                    shot.Height = scaled.Height;
                }
                finally
                {
                    if (!ReferenceEquals(scaled, frame)) scaled.Dispose();
                }
                if (shot.Jpeg == null || shot.Jpeg.Length == 0) shot.Problem = "编码 JPEG 失败";
                return shot;
            }
            catch (Exception error)
            {
                shot.Problem = "截屏失败：" + error.Message;
                return shot;
            }
            finally
            {
                if (frame != null) frame.Dispose();
            }
        }

        /// <summary>Last resort: blit whatever the window currently shows on screen.</summary>
        private static bool CopyFromWindow(IntPtr hwnd, IntPtr targetDc, int width, int height)
        {
            IntPtr windowDc = Native.GetWindowDC(hwnd);
            if (windowDc == IntPtr.Zero) return false;
            try
            {
                return Native.BitBlt(targetDc, 0, 0, width, height, windowDc, 0, 0, Native.SRCCOPY);
            }
            finally
            {
                Native.ReleaseDC(hwnd, windowDc);
            }
        }

        /// <summary>Minimal PrintWindow round trip, used to isolate capture failures.</summary>
        public static string Raw(IntPtr hwnd)
        {
            RECT rect;
            if (!Native.GetWindowRect(hwnd, out rect)) return "no rect";
            int width = rect.Width;
            int height = rect.Height;
            using (Bitmap bmp = new Bitmap(width, height, PixelFormat.Format24bppRgb))
            {
                using (Graphics graphics = Graphics.FromImage(bmp))
                {
                    IntPtr hdc = graphics.GetHdc();
                    bool ok = false;
                    try
                    {
                        ok = Native.PrintWindow(hwnd, hdc, Native.PW_RENDERFULLCONTENT);
                    }
                    finally
                    {
                        graphics.ReleaseHdc(hdc);
                    }
                    return "ok=" + ok + " " + width + "x" + height + " brightness=" + Brightness(bmp);
                }
            }
        }

        /// <summary>
        /// Last resort for a window that refuses to draw itself: read the pixels
        /// the compositor is showing at the window's screen rectangle. Only
        /// correct while the window is actually visible, which is the normal
        /// case when the player is looking at the game.
        /// </summary>
        private static bool CopyFromScreen(Bitmap target, RECT rect)
        {
            try
            {
                using (Graphics graphics = Graphics.FromImage(target))
                {
                    graphics.CopyFromScreen(rect.Left, rect.Top, 0, 0, target.Size, CopyPixelOperation.SourceCopy);
                }
                return true;
            }
            catch (Exception error)
            {
                Log.Write("capture: screen fallback failed", error);
                return false;
            }
        }

        /// <summary>Average of a coarse pixel grid, for the log only.</summary>
        private static double Brightness(Bitmap frame)
        {
            double sum = 0;
            int count = 0;
            for (int row = 0; row < 12; row++)
            {
                for (int column = 0; column < 12; column++)
                {
                    int x = Math.Min(frame.Width - 1, frame.Width * column / 12 + 5);
                    int y = Math.Min(frame.Height - 1, frame.Height * row / 12 + 5);
                    Color pixel = frame.GetPixel(x, y);
                    sum += (pixel.R + pixel.G + pixel.B) / 3.0;
                    count++;
                }
            }
            return count == 0 ? 0 : Math.Round(sum / count, 1);
        }

        /// <summary>Detect the all-black frame an uncooperative window returns.</summary>
        private static bool LooksBlank(Bitmap frame)
        {
            int width = frame.Width;
            int height = frame.Height;
            int first = 0;
            bool hasFirst = false;
            for (int row = 1; row < 8; row++)
            {
                for (int column = 1; column < 8; column++)
                {
                    Color pixel = frame.GetPixel(width * column / 8, height * row / 8);
                    int packed = (pixel.R << 16) | (pixel.G << 8) | pixel.B;
                    if (!hasFirst)
                    {
                        first = packed;
                        hasFirst = true;
                        continue;
                    }
                    if (packed != first) return false;
                }
            }
            return true;
        }

        private static Bitmap Downscale(Bitmap source, int maxEdge, out int width, out int height)
        {
            width = source.Width;
            height = source.Height;
            int longEdge = Math.Max(source.Width, source.Height);
            if (longEdge <= maxEdge) return source;

            double scale = maxEdge / (double)longEdge;
            int targetWidth = Math.Max(1, (int)Math.Round(source.Width * scale));
            int targetHeight = Math.Max(1, (int)Math.Round(source.Height * scale));
            Bitmap scaled = new Bitmap(targetWidth, targetHeight, PixelFormat.Format24bppRgb);
            using (Graphics graphics = Graphics.FromImage(scaled))
            {
                graphics.Clear(Color.Black);
                graphics.CompositingMode = CompositingMode.SourceCopy;
                graphics.CompositingQuality = CompositingQuality.HighQuality;
                graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                graphics.SmoothingMode = SmoothingMode.HighQuality;
                using (ImageAttributes attributes = new ImageAttributes())
                {
                    attributes.SetWrapMode(WrapMode.TileFlipXY);
                    graphics.DrawImage(
                        source,
                        new Rectangle(0, 0, targetWidth, targetHeight),
                        0,
                        0,
                        source.Width,
                        source.Height,
                        GraphicsUnit.Pixel,
                        attributes);
                }
            }
            width = targetWidth;
            height = targetHeight;
            return scaled;
        }

        public static byte[] EncodeJpeg(Bitmap bitmap, int quality)
        {
            ImageCodecInfo codec = null;
            foreach (ImageCodecInfo candidate in ImageCodecInfo.GetImageEncoders())
            {
                if (candidate.FormatID == ImageFormat.Jpeg.Guid)
                {
                    codec = candidate;
                    break;
                }
            }
            if (codec == null) return null;

            using (EncoderParameters parameters = new EncoderParameters(1))
            {
                parameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)quality);
                using (MemoryStream stream = new MemoryStream())
                {
                    bitmap.Save(stream, codec, parameters);
                    return stream.ToArray();
                }
            }
        }
    }
}
