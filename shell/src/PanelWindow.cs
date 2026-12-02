using System;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace GamePet
{
    /// <summary>
    /// The panel that asks the question and shows the answer. It hosts the page
    /// the plugin serves, so the whole look and the input behaviour live in
    /// <c>web/</c> and never need a rebuild of this exe.
    /// </summary>
    internal sealed class PanelWindow : Form
    {
        private const int CornerRadius = 14;

        private readonly WebView2 browser;
        private readonly Label fallback;
        private readonly bool devTools;
        private bool ready;
        private bool initialised;
        private string pendingUrl = string.Empty;
        private readonly System.Collections.Generic.List<string> pendingMessages = new System.Collections.Generic.List<string>();

        /// <summary>Raw JSON of every message the page posts.</summary>
        public event Action<string> PageMessage;

        public PanelWindow(bool devTools, int width, int height, Point location)
        {
            this.devTools = devTools;

            Text = "Game Pet";
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.FromArgb(20, 22, 28);
            Size = new Size(width, height);
            Location = location;
            KeyPreview = true;

            fallback = new Label();
            fallback.Dock = DockStyle.Fill;
            fallback.TextAlign = ContentAlignment.MiddleCenter;
            fallback.ForeColor = Color.FromArgb(232, 236, 245);
            fallback.BackColor = Color.FromArgb(20, 22, 28);
            fallback.Padding = new Padding(18);
            fallback.Visible = false;
            Controls.Add(fallback);

            browser = new WebView2();
            browser.Dock = DockStyle.Fill;
            browser.DefaultBackgroundColor = Color.FromArgb(20, 22, 28);
            Controls.Add(browser);

            UpdateRegion();
        }

        protected override async void OnShown(EventArgs e)
        {
            base.OnShown(e);
            await InitialiseBrowserAsync();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            UpdateRegion();
        }

        private void UpdateRegion()
        {
            if (Width <= 0 || Height <= 0) return;
            IntPtr handle = Native.CreateRoundRectRgn(0, 0, Width + 1, Height + 1, CornerRadius, CornerRadius);
            if (handle == IntPtr.Zero) return;
            try
            {
                Region previous = Region;
                Region = Region.FromHrgn(handle);
                if (previous != null) previous.Dispose();
            }
            finally
            {
                Native.DeleteObject(handle);
            }
        }

        private async Task InitialiseBrowserAsync()
        {
            if (initialised) return;
            initialised = true;
            try
            {
                CoreWebView2EnvironmentOptions options = new CoreWebView2EnvironmentOptions();
                options.Language = "zh-CN";
                CoreWebView2Environment environment = await CoreWebView2Environment.CreateAsync(
                    null,
                    Settings.WebViewDirectory,
                    options);
                await browser.EnsureCoreWebView2Async(environment);

                CoreWebView2 core = browser.CoreWebView2;
                core.Settings.AreDevToolsEnabled = devTools;
                core.Settings.AreDefaultContextMenusEnabled = devTools;
                core.Settings.IsStatusBarEnabled = false;
                core.Settings.AreBrowserAcceleratorKeysEnabled = devTools;
                core.Settings.IsSwipeNavigationEnabled = false;
                core.Settings.IsZoomControlEnabled = false;
                core.WebMessageReceived += OnWebMessage;
                core.NewWindowRequested += OnNewWindowRequested;
                ready = true;

                if (pendingUrl.Length > 0) core.Navigate(pendingUrl);
            }
            catch (Exception error)
            {
                ShowFallback(
                    "WebView2 没有起来：\r\n" + error.Message +
                    "\r\n\r\n装上 Microsoft Edge WebView2 Runtime 后重启本程序即可。");
            }
        }

        private void ShowFallback(string text)
        {
            try
            {
                browser.Visible = false;
                fallback.Text = text;
                fallback.Visible = true;
            }
            catch
            {
                /* nothing else to do */
            }
        }

        private void OnNewWindowRequested(object sender, CoreWebView2NewWindowRequestedEventArgs e)
        {
            e.Handled = true;
        }

        private void OnWebMessage(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            string json = string.Empty;
            try
            {
                json = e.WebMessageAsJson;
            }
            catch
            {
                json = string.Empty;
            }
            if (string.IsNullOrEmpty(json)) return;
            Action<string> handler = PageMessage;
            if (handler != null) handler(json);
        }

        /// <summary>Load the page and bring the panel up without resizing it.</summary>
        public void Open(string url, Point location, Size size)
        {
            pendingUrl = url;
            Size = size;
            Location = location;
            if (!Visible) Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
            BringToFront();
            if (ready && browser.CoreWebView2 != null)
            {
                string current = browser.CoreWebView2.Source;
                if (current == null || current.Length == 0 || current.IndexOf(url, StringComparison.OrdinalIgnoreCase) != 0)
                {
                    browser.CoreWebView2.Navigate(url);
                }
            }
            else if (!initialised)
            {
                /* OnShown drives initialisation */
            }
        }

        /// <summary>Show the panel again and focus the question box.</summary>
        public void Refocus()
        {
            if (!Visible) return;
            Activate();
            BringToFront();
            Send("{\"type\":\"focus\"}");
        }

        public bool PageReady
        {
            get { return ready; }
        }

        public void Send(string json)
        {
            if (!ready || browser.CoreWebView2 == null)
            {
                // The page may still be booting; hold the message instead of
                // dropping an answer that arrived early.
                if (pendingMessages.Count < 200) pendingMessages.Add(json);
                return;
            }
            FlushPending();
            Post(json);
        }

        /// <summary>Called when the page says it is ready.</summary>
        public void FlushPending()
        {
            if (!ready || browser.CoreWebView2 == null || pendingMessages.Count == 0) return;
            string[] queued = pendingMessages.ToArray();
            pendingMessages.Clear();
            for (int i = 0; i < queued.Length; i++) Post(queued[i]);
        }

        private void Post(string json)
        {
            try
            {
                browser.CoreWebView2.PostWebMessageAsJson(json);
            }
            catch
            {
                /* the page may be navigating */
            }
        }

        public void SendHint(string text)
        {
            Send("{\"type\":\"hint\",\"text\":" + Json.Quote(text) + "}");
        }

        public void SendContext(string windowTitle, string app)
        {
            Send("{\"type\":\"context\",\"windowTitle\":" + Json.Quote(windowTitle) + ",\"app\":" + Json.Quote(app) + "}");
        }

        public void SendCaptured(int width, int height)
        {
            Send("{\"type\":\"captured\",\"width\":" + width + ",\"height\":" + height + "}");
        }

        public void SendReset()
        {
            Send("{\"type\":\"reset\"}");
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                return;
            }
            base.OnFormClosing(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (browser != null) browser.Dispose();
                if (fallback != null) fallback.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
