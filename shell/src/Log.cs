using System;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace GamePet
{
    /// <summary>
    /// A deliberately dumb logger: one line per event in <c>gamepet.log</c> next
    /// to the exe. A window-less process is otherwise impossible to diagnose,
    /// and this file is also the first thing to ask a user for.
    /// </summary>
    internal static class Log
    {
        private static readonly object Gate = new object();
        private static string path;

        public static string FilePath
        {
            get
            {
                if (path == null)
                {
                    try
                    {
                        path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "gamepet.log");
                    }
                    catch
                    {
                        path = Path.Combine(Settings.AppDirectory, "gamepet.log");
                    }
                }
                return path;
            }
        }

        public static void Write(string message)
        {
            string line = DateTime.Now.ToString("HH:mm:ss.fff") + "  " + message;
            try
            {
                Console.WriteLine(line);
            }
            catch
            {
                /* no console attached */
            }
            try
            {
                lock (Gate)
                {
                    File.AppendAllText(FilePath, line + Environment.NewLine, new UTF8Encoding(false));
                }
            }
            catch
            {
                /* logging must never take the app down */
            }
        }

        public static void Write(string message, Exception error)
        {
            Write(message + " -> " + error.GetType().Name + ": " + error.Message);
            Write(error.StackTrace);
        }

        public static void Reset()
        {
            try
            {
                File.Delete(FilePath);
            }
            catch
            {
                /* nothing to clear */
            }
        }

        public static void ShowAndQuit(string title, string message)
        {
            Write("fatal: " + message);
            try
            {
                MessageBox.Show(message, title);
            }
            catch
            {
                /* headless */
            }
        }
    }
}
