using System;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;

namespace MetroTunes
{
    /// <summary>LocalSettings, which the app and the audio task share. Compiled into both.</summary>
    internal static class Settings
    {
        /// <summary>A line for each play, from the audio task to the app.</summary>
        public const string PlaysFile = "plays.log";

        private static object Get(string key) { return ApplicationData.Current.LocalSettings.Values[key]; }
        public static void Set(string key, object value) { ApplicationData.Current.LocalSettings.Values[key] = value; }
        public static string Text(string key) { return Get(key) as string ?? ""; }
        public static int Int(string key) { var v = Get(key); return v is int ? (int)v : 0; }
        public static long Long(string key) { var v = Get(key); return v is long ? (long)v : 0; }
        public static double Number(string key) { var v = Get(key); return v is double ? (double)v : 0; }
        public static bool Flag(string key) { var v = Get(key); return v is bool && (bool)v; }
    }

    internal static class VideoThumb
    {
        /// <summary>
        /// The link to another size of a video's thumbnail. hqdefault, sddefault and default have black bars
        /// built in; mqdefault (always there) and hq720 (not for every video) don't. Null for other pictures
        /// and for signed links (?sqp=), which are already cropped.
        /// </summary>
        public static string Sized(string url, string size)
        {
            if (url == null || url.IndexOf("ytimg.com/vi/", StringComparison.OrdinalIgnoreCase) < 0 || url.IndexOf('?') >= 0) return null;
            var slash = url.LastIndexOf('/');
            switch (url.Substring(slash + 1))
            {
                case "default.jpg":
                case "0.jpg":
                case "mqdefault.jpg":
                case "hqdefault.jpg":
                case "sddefault.jpg":
                    return url.Substring(0, slash + 1) + size + ".jpg";
                default: return null;
            }
        }

        public static string WithoutBars(string url) { return Sized(url, "mqdefault") ?? url; }
    }

    /// <summary>A small log file per process, started afresh when it gets big.</summary>
    internal static class Log
    {
#if TASK
        private const string Name = "task.txt";
#else
        private const string Name = "app.txt";
#endif
        private static readonly SemaphoreSlim Gate = new SemaphoreSlim(1, 1);
        private static int _lines;

        public static void Write(string line) { var ignored = WriteAsync(line); }

        public static async Task WriteAsync(string line)
        {
            line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) + "  " + line + "\r\n";
            await Gate.WaitAsync();
            try
            {
                var file = await ApplicationData.Current.LocalFolder.CreateFileAsync(Name, CreationCollisionOption.OpenIfExists);
                if (_lines++ % 200 == 0 && (await file.GetBasicPropertiesAsync()).Size > 200000) await FileIO.WriteTextAsync(file, line);
                else await FileIO.AppendTextAsync(file, line);
            }
            catch (Exception) { }
            finally { Gate.Release(); }
        }

        /// <summary>One of the two logs; "" when there is none, or the other process is writing in it.</summary>
        public static async Task<string> ReadAsync(string name)
        {
            for (var attempt = 0; attempt < 3; attempt++)
            {
                try { return await FileIO.ReadTextAsync(await ApplicationData.Current.LocalFolder.GetFileAsync(name)); }
                catch (System.IO.FileNotFoundException) { return ""; }
                catch (Exception) { }
                await Task.Delay(100);
            }
            return "";
        }
    }
}
