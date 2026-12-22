using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Windows.Data.Json;
using Windows.UI;
using MetroTunes.Core;
using Windows.Storage;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;

namespace MetroTunes
{
    public sealed class Song : INotifyPropertyChanged
    {
        private static readonly Brush White = new SolidColorBrush(Colors.White), Accent = new SolidColorBrush(Color.FromArgb(255, 255, 46, 128));
        private bool _current;

        public string Id { get; set; }
        public string Title { get; set; }
        public string Artist { get; set; }
        public string Length { get; set; }
        public string Thumb { get; set; }
        /// <summary>Place in the queue before shuffling.</summary>
        public int Order { get; set; }

        public string Detail { get { return string.IsNullOrEmpty(Length) ? Artist : Artist + " \u00B7 " + Length; } }
        public string BigThumb { get { return Sized(Thumb, 544); } }
        public Brush TitleBrush { get { return _current ? Accent : White; } }
        public double Marker { get { return _current ? 1 : 0; } }

        public bool Current
        {
            get { return _current; }
            set
            {
                if (_current == value) return;
                _current = value;
                if (PropertyChanged == null) return;
                PropertyChanged(this, new PropertyChangedEventArgs("TitleBrush"));
                PropertyChanged(this, new PropertyChangedEventArgs("Marker"));
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;

        public const string LocalPrefix = "local:";
        public bool IsLocal { get { return Id.StartsWith(LocalPrefix, StringComparison.Ordinal); } }
        public string Path { get { return Id.Substring(LocalPrefix.Length); } }

        private object _picture;
        private bool _loading;

        /// <summary>For lists: a link, or the art inside a phone file, read when it is first shown.</summary>
        public object Picture
        {
            get
            {
                if (!IsLocal) return string.IsNullOrEmpty(Thumb) ? null : Thumb;
                if (_picture == null && !_loading) { _loading = true; LoadPicture(); }
                return _picture;
            }
        }

        private async void LoadPicture()
        {
            _picture = await FileArtAsync(120);
            if (_picture != null && PropertyChanged != null) PropertyChanged(this, new PropertyChangedEventArgs("Picture"));
        }

        private static readonly System.Threading.SemaphoreSlim ArtGate = new System.Threading.SemaphoreSlim(2, 2);

        /// <summary>The cover in the file's tags, or null.</summary>
        public async Task<ImageSource> FileArtAsync(int size)
        {
            await ArtGate.WaitAsync();   // a long list asks for many at once
            try
            {
                var file = await StorageFile.GetFileFromPathAsync(Path);
                byte[] cover;
                using (var stream = await file.OpenStreamForReadAsync()) cover = await Task.Run(() => CoverArt.Read(stream));
                if (cover == null) return null;
                var picture = new BitmapImage { DecodePixelWidth = size };
                using (var memory = new Windows.Storage.Streams.InMemoryRandomAccessStream())
                {
                    await memory.WriteAsync(cover.AsBuffer());
                    memory.Seek(0);
                    await picture.SetSourceAsync(memory);
                }
                return picture;
            }
            catch (Exception ex) { Log.Write("cover: 0x" + ex.HResult.ToString("X8") + " " + Title); return null; }
            finally { ArtGate.Release(); }
        }

        public static string Sized(string url, int size)
        {
            return string.IsNullOrEmpty(url) ? "" : Regex.Replace(url, "=w[0-9]+-h[0-9]+.*$", "=w" + size + "-h" + size + "-l90-rj");
        }

        public static Song From(Track t)
        {
            return new Song { Id = t.VideoId, Title = t.Title ?? "", Artist = t.Artist ?? "", Length = t.DurationText, Thumb = Sized(t.ThumbUrl, 120) };
        }

        public Track ToTrack()
        {
            return new Track { VideoId = Id, Title = Title, Artist = Artist, Duration = (int)App.Seconds(Length), ThumbUrl = Sized(Thumb, 544) };
        }

        public JsonObject ToJson()
        {
            var o = new JsonObject();
            o["id"] = JsonValue.CreateStringValue(Id);
            o["title"] = JsonValue.CreateStringValue(Title);
            o["artist"] = JsonValue.CreateStringValue(Artist ?? "");
            o["length"] = JsonValue.CreateStringValue(Length ?? "");
            o["thumb"] = JsonValue.CreateStringValue(Thumb ?? "");
            o["order"] = JsonValue.CreateNumberValue(Order);
            return o;
        }

        public static Song FromJson(JsonObject o)
        {
            return new Song
            {
                Id = o.GetNamedString("id"), Title = o.GetNamedString("title"), Artist = o.GetNamedString("artist"),
                Length = o.GetNamedString("length"), Thumb = o.GetNamedString("thumb"), Order = (int)o.GetNamedNumber("order")
            };
        }

        public Song Copy(int order) { return new Song { Id = Id, Title = Title, Artist = Artist, Length = Length, Thumb = Thumb, Order = order }; }
    }
}
