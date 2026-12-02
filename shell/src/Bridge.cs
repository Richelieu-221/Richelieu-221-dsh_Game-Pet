using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;

namespace GamePet
{
    /// <summary>What <c>bridge.json</c> says: where the Harness listens and the shared token.</summary>
    internal sealed class BridgeInfo
    {
        public string Origin = string.Empty;
        public string Token = string.Empty;
        public string Source = string.Empty;

        public string PanelUrl
        {
            get { return Origin.TrimEnd('/') + "/game-pet/ui"; }
        }
    }

    /// <summary>One in-flight ask, cancellable from the UI thread.</summary>
    internal sealed class AskJob
    {
        private HttpWebRequest request;

        public volatile bool Cancelled;

        public void Attach(HttpWebRequest value)
        {
            request = value;
            if (Cancelled) Abort();
        }

        public void Cancel()
        {
            Cancelled = true;
            Abort();
        }

        private void Abort()
        {
            try
            {
                HttpWebRequest current = request;
                if (current != null) current.Abort();
            }
            catch
            {
                /* already finished */
            }
        }
    }

    internal static class Bridge
    {
        public static string HomeRoot()
        {
            string fromEnv = Environment.GetEnvironmentVariable("DSH_HOME");
            if (!string.IsNullOrEmpty(fromEnv) && fromEnv.Trim() != string.Empty) return fromEnv.Trim();
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(profile, ".dsh");
        }

        public static string BridgeFilePath()
        {
            return Path.Combine(HomeRoot(), "game-pet", "bridge.json");
        }

        /// <summary>Read the bridge file the plugin republishes on every boot.</summary>
        public static BridgeInfo Read()
        {
            try
            {
                string path = BridgeFilePath();
                if (!File.Exists(path)) return null;
                object parsed = Json.TryParse(File.ReadAllText(path, Encoding.UTF8));
                if (parsed == null) return null;
                string origin = Json.GetString(parsed, "origin", string.Empty);
                string token = Json.GetString(parsed, "token", string.Empty);
                if (origin == string.Empty || token == string.Empty) return null;
                BridgeInfo info = new BridgeInfo();
                info.Origin = origin;
                info.Token = token;
                info.Source = path;
                return info;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Run one ask and hand every NDJSON event to <paramref name="onEvent"/>.
        /// Blocks until the stream ends; call it on a background thread.
        /// </summary>
        public static void Ask(
            BridgeInfo info,
            string question,
            string historyJson,
            Shot shot,
            int maxTokens,
            AskJob job,
            Action<object> onEvent)
        {
            if (info == null)
            {
                Emit(onEvent, "error", "没有读到 bridge.json：先启动一次 DSH 桌面端");
                return;
            }

            try
            {
                string body = BuildBody(question, historyJson, shot, maxTokens);
                byte[] payload = Encoding.UTF8.GetBytes(body);
                Log.Write("ask: post " + info.Origin + "/game-pet/ask from " + info.Source
                    + " token=" + (info.Token.Length > 8 ? info.Token.Substring(0, 8) : info.Token)
                    + " body=" + payload.Length + " bytes");

                HttpWebRequest request = (HttpWebRequest)WebRequest.Create(info.Origin.TrimEnd('/') + "/game-pet/ask");
                request.Method = "POST";
                request.ContentType = "application/json; charset=utf-8";
                // Lowercase on purpose: some carriers deliver header names with
                // their original casing, and a lowercase name survives both.
                request.Headers["x-game-pet-token"] = info.Token;
                request.UserAgent = "GamePet/0.1";
                request.Timeout = 90000;
                request.ReadWriteTimeout = 300000;
                request.KeepAlive = false;
                request.ServicePoint.Expect100Continue = false;
                if (job != null) job.Attach(request);

                request.ContentLength = payload.Length;
                using (Stream upload = request.GetRequestStream())
                {
                    upload.Write(payload, 0, payload.Length);
                }

                using (WebResponse response = request.GetResponse())
                using (Stream stream = response.GetResponseStream())
                using (StreamReader reader = new StreamReader(stream, Encoding.UTF8))
                {
                    while (true)
                    {
                        if (job != null && job.Cancelled) return;
                        string line = reader.ReadLine();
                        if (line == null) return;
                        if (line.Length == 0) continue;
                        object parsed = Json.TryParse(line);
                        if (parsed != null) onEvent(parsed);
                    }
                }
            }
            catch (WebException error)
            {
                if (job != null && job.Cancelled)
                {
                    Emit(onEvent, "error", "已取消");
                    return;
                }
                string detail = DescribeFailure(error);
                Emit(onEvent, "error", detail);
            }
            catch (Exception error)
            {
                if (job != null && job.Cancelled)
                {
                    Emit(onEvent, "error", "已取消");
                    return;
                }
                Emit(onEvent, "error", error.Message);
            }
        }

        private static string DescribeFailure(WebException error)
        {
            HttpWebResponse failed = error.Response as HttpWebResponse;
            if (failed == null) return "连不上 DSH：" + error.Message;
            try
            {
                using (Stream stream = failed.GetResponseStream())
                {
                    if (stream != null)
                    {
                        using (StreamReader reader = new StreamReader(stream, Encoding.UTF8))
                        {
                            string text = reader.ReadToEnd();
                            object parsed = Json.TryParse(text);
                            if (parsed != null)
                            {
                                string message = Json.GetString(parsed, "error", string.Empty);
                                if (message != string.Empty) return message;
                            }
                            if (text.Length > 0) return text.Length > 300 ? text.Substring(0, 300) : text;
                        }
                    }
                }
            }
            catch
            {
                /* fall through to the status line */
            }
            return "HTTP " + (int)failed.StatusCode;
        }

        private static void Emit(Action<object> onEvent, string type, string message)
        {
            Dictionary<string, object> payload = new Dictionary<string, object>(StringComparer.Ordinal);
            payload["t"] = type;
            payload["message"] = message;
            try
            {
                onEvent(payload);
            }
            catch
            {
                /* the panel may already be gone */
            }
        }

        private static string BuildBody(string question, string historyJson, Shot shot, int maxTokens)
        {
            StringBuilder builder = new StringBuilder(1024 + (shot != null && shot.Jpeg != null ? shot.Jpeg.Length * 4 / 3 + 64 : 0));
            builder.Append("{\"question\":").Append(Json.Quote(question));
            builder.Append(",\"history\":");
            builder.Append(string.IsNullOrEmpty(historyJson) ? "[]" : historyJson);
            if (maxTokens > 0) builder.Append(",\"maxTokens\":").Append(maxTokens);
            if (shot != null)
            {
                builder.Append(",\"context\":{\"windowTitle\":").Append(Json.Quote(shot.Title));
                builder.Append(",\"app\":").Append(Json.Quote(shot.Process)).Append('}');
                if (shot.Jpeg != null && shot.Jpeg.Length > 0)
                {
                    builder.Append(",\"image\":{\"mime\":\"image/jpeg\",\"base64\":\"");
                    builder.Append(Convert.ToBase64String(shot.Jpeg));
                    builder.Append("\"}");
                }
            }
            builder.Append('}');
            return builder.ToString();
        }
    }
}
