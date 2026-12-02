using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Net;

namespace GamePet
{
    /// <summary>
    /// The pet's pictures. They live next to the exe so they can be replaced
    /// without a rebuild, and a newer copy is pulled from the plugin on start so
    /// editing <c>web/assets/pet-*.png</c> updates the pet too.
    /// </summary>
    internal static class Assets
    {
        public static readonly string[] Moods = new string[] { "idle", "blink", "think", "happy" };

        public static Dictionary<string, Bitmap> LoadAll(string exeDirectory)
        {
            Dictionary<string, Bitmap> loaded = new Dictionary<string, Bitmap>(StringComparer.Ordinal);
            foreach (string mood in Moods)
            {
                Bitmap bitmap = LoadOne(mood, exeDirectory);
                if (bitmap != null) loaded[mood] = bitmap;
            }
            return loaded;
        }

        private static Bitmap LoadOne(string mood, string exeDirectory)
        {
            string fileName = "pet-" + mood + ".png";
            string[] candidates = new string[]
            {
                Path.Combine(Settings.SpriteCacheDirectory, fileName),
                Path.Combine(exeDirectory, "sprites", fileName),
            };
            foreach (string candidate in candidates)
            {
                try
                {
                    if (!File.Exists(candidate)) continue;
                    using (FileStream stream = File.OpenRead(candidate))
                    {
                        using (Image image = Image.FromStream(stream))
                        {
                            Bitmap copy = new Bitmap(image.Width, image.Height, PixelFormat.Format32bppPArgb);
                            using (Graphics graphics = Graphics.FromImage(copy))
                            {
                                graphics.Clear(Color.Transparent);
                                graphics.CompositingQuality = CompositingQuality.HighQuality;
                                graphics.DrawImage(image, new Rectangle(0, 0, image.Width, image.Height));
                            }
                            return copy;
                        }
                    }
                }
                catch
                {
                    /* try the next location */
                }
            }
            return null;
        }

        /// <summary>Best-effort refresh so a sprite edit in the plugin reaches the pet.</summary>
        public static void RefreshFromBridge(BridgeInfo info)
        {
            if (info == null) return;
            try
            {
                Directory.CreateDirectory(Settings.SpriteCacheDirectory);
            }
            catch
            {
                return;
            }
            foreach (string mood in Moods)
            {
                try
                {
                    string url = info.Origin.TrimEnd('/') + "/game-pet/assets/pet-" + mood + ".png";
                    HttpWebRequest request = (HttpWebRequest)WebRequest.Create(url);
                    request.Timeout = 4000;
                    request.ReadWriteTimeout = 4000;
                    request.KeepAlive = false;
                    request.ServicePoint.Expect100Continue = false;
                    using (WebResponse response = request.GetResponse())
                    using (Stream stream = response.GetResponseStream())
                    {
                        if (stream == null) continue;
                        using (MemoryStream buffer = new MemoryStream())
                        {
                            stream.CopyTo(buffer);
                            if (buffer.Length == 0) continue;
                            File.WriteAllBytes(Path.Combine(Settings.SpriteCacheDirectory, "pet-" + mood + ".png"), buffer.ToArray());
                        }
                    }
                }
                catch
                {
                    /* an unreachable bridge just means the shipped sprites stay */
                }
            }
        }

        /// <summary>Fallback when no sprite file exists at all: a flat bee-ish disc.</summary>
        public static Bitmap DrawFallback(int size)
        {
            Bitmap bitmap = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
            using (Graphics graphics = Graphics.FromImage(bitmap))
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                graphics.Clear(Color.Transparent);
                RectangleF body = new RectangleF(size * 0.08f, size * 0.16f, size * 0.84f, size * 0.76f);
                using (SolidBrush brush = new SolidBrush(Color.FromArgb(255, 255, 197, 61)))
                {
                    graphics.FillEllipse(brush, body);
                }
                using (Pen pen = new Pen(Color.FromArgb(255, 176, 128, 8), Math.Max(1f, size * 0.02f)))
                {
                    graphics.DrawEllipse(pen, body);
                }
                using (SolidBrush eye = new SolidBrush(Color.FromArgb(255, 36, 26, 16)))
                {
                    float radius = size * 0.07f;
                    graphics.FillEllipse(eye, size * 0.34f - radius, size * 0.44f - radius, radius * 2, radius * 2);
                    graphics.FillEllipse(eye, size * 0.66f - radius, size * 0.44f - radius, radius * 2, radius * 2);
                }
            }
            return bitmap;
        }
    }
}
