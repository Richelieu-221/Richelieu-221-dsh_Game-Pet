using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace GamePet
{
    /// <summary>
    /// The floating pet itself: a per-pixel-alpha layered window that never
    /// takes focus. It is drawn with UpdateLayeredWindow rather than GDI+, so
    /// the mascot's soft edges stay clean over the game.
    /// </summary>
    internal sealed class PetWindow : Form
    {
        private const int TickMilliseconds = 50;
        private const int BobPeriodTicks = 48;

        private Dictionary<string, Bitmap> sprites;
        private readonly double scale;
        private Bitmap surface;
        private IntPtr surfaceHandle = IntPtr.Zero;
        private IntPtr screenDc = IntPtr.Zero;
        private IntPtr memoryDc = IntPtr.Zero;
        private SIZE surfaceSize;

        private string shownMood = string.Empty;
        private string wantMood = "idle";
        private bool busy;
        private bool blinking;
        private int blinkCountdownTicks = 90;
        private int blinkRemainingTicks;
        private int happyRemainingTicks;
        private int tick;

        private Point baseLocation;
        private Point lastPushed;
        private bool dragging;
        private bool dragged;
        private Point dragCursorStart;
        private Point dragWindowStart;
        private Timer animation;
        private int pushFailures;
        private int pushSuccesses;

        public event EventHandler PetClicked;

        public event EventHandler ContextRequested;

        public PetWindow(Dictionary<string, Bitmap> sprites, double scale, Point location)
        {
            this.sprites = sprites;
            this.scale = scale;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.Magenta;
            DoubleBuffered = true;
            SetStyle(ControlStyles.Opaque, true);
            SetStyle(ControlStyles.UserPaint, true);

            baseLocation = location;
            lastPushed = new Point(int.MinValue, int.MinValue);

            Random random = new Random();
            blinkCountdownTicks = 60 + random.Next(80);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams parameters = base.CreateParams;
                parameters.ExStyle |= Native.WS_EX_LAYERED | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE;
                return parameters;
            }
        }

        protected override bool ShowWithoutActivation
        {
            get { return true; }
        }

        public void Start()
        {
            animation = new Timer();
            animation.Interval = TickMilliseconds;
            animation.Tick += OnTick;
            animation.Start();
            RaiseTopmost();
        }

        /// <summary>
        /// WS_EX_TOPMOST alone does not put the pet above another topmost
        /// window that was activated later, so re-assert the z-order explicitly.
        /// </summary>
        public void RaiseTopmost()
        {
            if (!IsHandleCreated) return;
            Native.SetWindowPos(
                Handle,
                Native.HWND_TOPMOST,
                0,
                0,
                0,
                0,
                Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        }

        public void SetBusy(bool value)
        {
            busy = value;
            if (value) happyRemainingTicks = 0;
        }

        public void Celebrate()
        {
            happyRemainingTicks = 26;
        }

        /// <summary>Swap the sprite set at runtime, so a skin edit needs no restart.</summary>
        public void ReplaceSprites(Dictionary<string, Bitmap> next)
        {
            if (next == null || next.Count == 0) return;
            sprites = next;
            shownMood = string.Empty;
            PushFrame(true);
        }

        public void MoveTo(Point location)
        {
            baseLocation = Clamp(location);
            PushFrame(true);
        }

        public Point HomeLocation
        {
            get { return baseLocation; }
        }

        public Size PetSize
        {
            get { return new Size(surfaceSize.cx, surfaceSize.cy); }
        }

        private void OnTick(object sender, EventArgs e)
        {
            tick++;

            if (!busy)
            {
                blinkCountdownTicks--;
                if (blinking)
                {
                    blinkRemainingTicks--;
                    if (blinkRemainingTicks <= 0)
                    {
                        blinking = false;
                        blinkCountdownTicks = 60 + new Random().Next(90);
                    }
                }
                else if (blinkCountdownTicks <= 0)
                {
                    blinking = true;
                    blinkRemainingTicks = 3;
                }
                if (happyRemainingTicks > 0) happyRemainingTicks--;
            }

            string wanted = busy ? "think" : (blinking ? "blink" : (happyRemainingTicks > 0 ? "happy" : "idle"));
            if (wanted != wantMood)
            {
                wantMood = wanted;
                PushFrame(true);
                return;
            }
            PushFrame(false);
        }

        /// <summary>Rebuild the layered surface when the sprite changes, otherwise just move it.</summary>
        private void PushFrame(bool rebuild)
        {
            if (!IsHandleCreated) return;

            Bitmap wanted = ResolveSprite(wantMood);
            if (wanted == null) return;

            if (rebuild || surface == null)
            {
                if (screenDc == IntPtr.Zero) screenDc = Native.GetDC(IntPtr.Zero);
                if (memoryDc == IntPtr.Zero) memoryDc = Native.CreateCompatibleDC(screenDc);

                int width = Math.Max(8, (int)Math.Round(wanted.Width * scale));
                int height = Math.Max(8, (int)Math.Round(wanted.Height * scale));

                Bitmap fresh = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
                using (Graphics graphics = Graphics.FromImage(fresh))
                {
                    graphics.Clear(Color.Transparent);
                    graphics.CompositingQuality = CompositingQuality.HighQuality;
                    graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    graphics.DrawImage(wanted, new Rectangle(0, 0, width, height));
                }

                IntPtr freshHandle = fresh.GetHbitmap(Color.FromArgb(0));
                Native.SelectObject(memoryDc, freshHandle);

                if (surfaceHandle != IntPtr.Zero) Native.DeleteObject(surfaceHandle);
                if (surface != null) surface.Dispose();

                surface = fresh;
                surfaceHandle = freshHandle;
                surfaceSize = new SIZE(width, height);
                shownMood = wantMood;
            }

            if (surface == null || surfaceHandle == IntPtr.Zero) return;

            int amplitude = Math.Max(1, (int)Math.Round(3.0 * scale));
            double phase = (2.0 * Math.PI * (tick % BobPeriodTicks)) / BobPeriodTicks;
            int bob = busy ? 0 : (int)Math.Round(amplitude * Math.Sin(phase));

            Point target = new Point(baseLocation.X, baseLocation.Y + bob);
            Push(target);
        }

        private void Push(Point top)
        {
            POINT destination = new POINT(top.X, top.Y);
            POINT source = new POINT(0, 0);
            BLENDFUNCTION blend = new BLENDFUNCTION();
            blend.BlendOp = Native.AC_SRC_OVER;
            blend.BlendFlags = 0;
            blend.SourceConstantAlpha = 255;
            blend.AlphaFormat = Native.AC_SRC_ALPHA;

            bool ok = Native.UpdateLayeredWindow(
                Handle,
                screenDc,
                ref destination,
                ref surfaceSize,
                memoryDc,
                ref source,
                0,
                ref blend,
                Native.ULW_ALPHA);

            if (!ok && pushFailures < 3)
            {
                pushFailures++;
                Log.Write("UpdateLayeredWindow failed err=" + Marshal.GetLastWin32Error()
                    + " at " + top.X + "," + top.Y + " size=" + surfaceSize.cx + "x" + surfaceSize.cy);
            }
            else if (ok && pushSuccesses < 1)
            {
                pushSuccesses++;
                Log.Write("UpdateLayeredWindow ok at " + top.X + "," + top.Y
                    + " size=" + surfaceSize.cx + "x" + surfaceSize.cy
                    + " visible=" + Visible + " exstyle=0x" + Native.GetWindowLong(Handle, -20).ToString("X8"));
            }

            lastPushed = top;
        }

        private Bitmap ResolveSprite(string mood)
        {
            Bitmap found;
            if (sprites.TryGetValue(mood, out found)) return found;
            if (sprites.TryGetValue("idle", out found)) return found;
            foreach (KeyValuePair<string, Bitmap> pair in sprites) return pair.Value;
            return null;
        }

        private Point Clamp(Point location)
        {
            Rectangle bounds = SystemInformation.VirtualScreen;
            int width = surfaceSize.cx > 0 ? surfaceSize.cx : 120;
            int height = surfaceSize.cy > 0 ? surfaceSize.cy : 120;
            int x = Math.Max(bounds.Left - width / 3, Math.Min(location.X, bounds.Right - width * 2 / 3));
            int y = Math.Max(bounds.Top - height / 3, Math.Min(location.Y, bounds.Bottom - height * 2 / 3));
            return new Point(x, y);
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == Native.WM_MOUSEACTIVATE)
            {
                message.Result = (IntPtr)Native.MA_NOACTIVATE;
                return;
            }
            if (message.Msg == Native.WM_LBUTTONDOWN)
            {
                dragging = true;
                dragged = false;
                dragCursorStart = Cursor.Position;
                dragWindowStart = baseLocation;
                return;
            }
            if (message.Msg == Native.WM_MOUSEMOVE && dragging)
            {
                Point current = Cursor.Position;
                int dx = current.X - dragCursorStart.X;
                int dy = current.Y - dragCursorStart.Y;
                if (Math.Abs(dx) > 3 || Math.Abs(dy) > 3)
                {
                    dragged = true;
                    baseLocation = Clamp(new Point(dragWindowStart.X + dx, dragWindowStart.Y + dy));
                }
                return;
            }
            if (message.Msg == Native.WM_LBUTTONUP)
            {
                bool wasDragging = dragged;
                dragging = false;
                dragged = false;
                if (!wasDragging) RaiseClicked();
                return;
            }
            if (message.Msg == Native.WM_RBUTTONUP)
            {
                if (ContextRequested != null) ContextRequested(this, EventArgs.Empty);
                return;
            }
            base.WndProc(ref message);
        }

        private void RaiseClicked()
        {
            if (PetClicked != null) PetClicked(this, EventArgs.Empty);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            /* the layered surface owns every pixel */
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            /* the layered surface owns every pixel */
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (animation != null)
                {
                    animation.Stop();
                    animation.Dispose();
                    animation = null;
                }
                if (surfaceHandle != IntPtr.Zero)
                {
                    Native.DeleteObject(surfaceHandle);
                    surfaceHandle = IntPtr.Zero;
                }
                if (surface != null)
                {
                    surface.Dispose();
                    surface = null;
                }
                if (memoryDc != IntPtr.Zero)
                {
                    Native.DeleteDC(memoryDc);
                    memoryDc = IntPtr.Zero;
                }
                if (screenDc != IntPtr.Zero)
                {
                    Native.ReleaseDC(IntPtr.Zero, screenDc);
                    screenDc = IntPtr.Zero;
                }
            }
            base.Dispose(disposing);
        }
    }
}
