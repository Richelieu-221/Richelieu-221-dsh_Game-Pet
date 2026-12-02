using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace GamePet
{
    /// <summary>Everything the shell remembers between runs.</summary>
    internal sealed class Settings
    {
        public string Hotkey = "Ctrl+Alt+G";
        public int PetX = -1;
        public int PetY = -1;
        public double PetScale = 0.55;
        public int MaxEdge = 1600;
        public int JpegQuality = 82;
        public int MaxTokens = 0;
        public string Provider = "";
        public string Model = "";
        public int PanelWidth = 440;
        public int PanelHeight = 380;
        public bool DevTools = false;

        private static string resolvedDirectory;

        /// <summary>
        /// The first writable home for settings and the sprite cache. Usually
        /// %LOCALAPPDATA%\GamePet, but a locked-down or sandboxed account can
        /// refuse it, so the exe directory and the temp folder are fallbacks.
        /// </summary>
        public static string AppDirectory
        {
            get
            {
                if (resolvedDirectory != null) return resolvedDirectory;
                string[] candidates = new string[]
                {
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GamePet"),
                    Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data"),
                    Path.Combine(Path.GetTempPath(), "GamePet"),
                };
                foreach (string candidate in candidates)
                {
                    try
                    {
                        if (!Directory.Exists(candidate)) Directory.CreateDirectory(candidate);
                        string probe = Path.Combine(candidate, ".write-probe");
                        File.WriteAllText(probe, "ok");
                        File.Delete(probe);
                        resolvedDirectory = candidate;
                        return candidate;
                    }
                    catch
                    {
                        /* try the next candidate */
                    }
                }
                resolvedDirectory = Path.GetTempPath();
                return resolvedDirectory;
            }
        }

        public static string FilePath
        {
            get { return Path.Combine(AppDirectory, "settings.json"); }
        }

        public static string SpriteCacheDirectory
        {
            get { return Path.Combine(AppDirectory, "sprites"); }
        }

        public static string WebViewDirectory
        {
            get { return Path.Combine(AppDirectory, "webview"); }
        }

        public static Settings Load()
        {
            Settings settings = new Settings();
            try
            {
                if (!File.Exists(FilePath)) return settings;
                object parsed = Json.TryParse(File.ReadAllText(FilePath, Encoding.UTF8));
                if (parsed == null) return settings;
                settings.Hotkey = Json.GetString(parsed, "hotkey", settings.Hotkey);
                settings.PetX = Json.GetInt(parsed, "petX", settings.PetX);
                settings.PetY = Json.GetInt(parsed, "petY", settings.PetY);
                settings.PetScale = Json.GetNumber(parsed, "petScale", settings.PetScale);
                settings.MaxEdge = Json.GetInt(parsed, "maxEdge", settings.MaxEdge);
                settings.JpegQuality = Json.GetInt(parsed, "jpegQuality", settings.JpegQuality);
                settings.MaxTokens = Json.GetInt(parsed, "maxTokens", settings.MaxTokens);
                settings.Provider = Json.GetString(parsed, "provider", settings.Provider);
                settings.Model = Json.GetString(parsed, "model", settings.Model);
                settings.PanelWidth = Json.GetInt(parsed, "panelWidth", settings.PanelWidth);
                settings.PanelHeight = Json.GetInt(parsed, "panelHeight", settings.PanelHeight);
                settings.DevTools = Json.GetBool(parsed, "devTools", settings.DevTools);
            }
            catch
            {
                /* a corrupt settings file must not stop the pet from starting */
            }
            settings.Normalize();
            return settings;
        }

        private void Normalize()
        {
            if (string.IsNullOrEmpty(Hotkey)) Hotkey = "Ctrl+Alt+G";
            if (PetScale < 0.2 || PetScale > 2.0) PetScale = 0.55;
            if (MaxEdge < 480) MaxEdge = 480;
            if (MaxEdge > 2600) MaxEdge = 2600;
            if (JpegQuality < 40) JpegQuality = 40;
            if (JpegQuality > 95) JpegQuality = 95;
            if (PanelWidth < 320) PanelWidth = 320;
            if (PanelWidth > 900) PanelWidth = 900;
            if (PanelHeight < 260) PanelHeight = 260;
            if (PanelHeight > 900) PanelHeight = 900;
            if (MaxTokens < 0) MaxTokens = 0;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(AppDirectory);
                StringBuilder builder = new StringBuilder();
                builder.Append("{\n");
                builder.Append("  \"hotkey\": ").Append(Json.Quote(Hotkey)).Append(",\n");
                builder.Append("  \"petX\": ").Append(PetX).Append(",\n");
                builder.Append("  \"petY\": ").Append(PetY).Append(",\n");
                builder.Append("  \"petScale\": ").Append(PetScale.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)).Append(",\n");
                builder.Append("  \"maxEdge\": ").Append(MaxEdge).Append(",\n");
                builder.Append("  \"jpegQuality\": ").Append(JpegQuality).Append(",\n");
                builder.Append("  \"maxTokens\": ").Append(MaxTokens).Append(",\n");
                builder.Append("  \"provider\": ").Append(Json.Quote(Provider)).Append(",\n");
                builder.Append("  \"model\": ").Append(Json.Quote(Model)).Append(",\n");
                builder.Append("  \"panelWidth\": ").Append(PanelWidth).Append(",\n");
                builder.Append("  \"panelHeight\": ").Append(PanelHeight).Append(",\n");
                builder.Append("  \"devTools\": ").Append(DevTools ? "true" : "false").Append("\n");
                builder.Append("}\n");
                File.WriteAllText(FilePath, builder.ToString(), new UTF8Encoding(false));
            }
            catch
            {
                /* saving is best effort */
            }
        }
    }
}
