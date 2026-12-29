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
        private string _thumb;
        public string Thumb { get { return _thumb; } set { _thumb = VideoThumb.WithoutBars(value); } }
        public string Album { get; set; }
        public string ArtistId { get; set; }
        public string AlbumId { get; set; }
        /// <summary>Place in the queue before shuffling.</summary>
        public int Order { get; set; }

        public string Detail { get { return Artist; } }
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
                var cover = await CoverBytesAsync();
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

        /// <summary>The picture file inside a phone file's tags, or null.</summary>
        public async Task<byte[]> CoverBytesAsync()
        {
            var file = await StorageFile.GetFileFromPathAsync(Path);
            using (var stream = await file.OpenStreamForReadAsync()) return await Task.Run(() => CoverArt.Read(stream));
        }

        public static string Sized(string url, int size)
        {
            return string.IsNullOrEmpty(url) ? "" : Regex.Replace(VideoThumb.WithoutBars(url), "=w[0-9]+-h[0-9]+.*$", "=w" + size + "-h" + size + "-l90-rj");
        }

        public static Song From(Track t)
        {
            return new Song { Id = t.VideoId, Title = t.Title ?? "", Artist = t.Artist ?? "", Length = t.DurationText, Thumb = Sized(t.ThumbUrl, 120), Album = t.Album, ArtistId = t.ArtistId, AlbumId = t.AlbumId };
        }

        public Track ToTrack()
        {
            return new Track { VideoId = Id, Title = Title, Artist = Artist, Duration = (int)App.Seconds(Length), ThumbUrl = Sized(Thumb, 544), Album = Album, ArtistId = ArtistId, AlbumId = AlbumId };
        }

        public JsonObject ToJson()
        {
            var o = new JsonObject();
            o["id"] = JsonValue.CreateStringValue(Id);
            o["title"] = JsonValue.CreateStringValue(Title);
            o["artist"] = JsonValue.CreateStringValue(Artist ?? "");
            o["length"] = JsonValue.CreateStringValue(Length ?? "");
            o["thumb"] = JsonValue.CreateStringValue(Thumb ?? "");
            if (!string.IsNullOrEmpty(Album)) o["album"] = JsonValue.CreateStringValue(Album);
            if (!string.IsNullOrEmpty(ArtistId)) o["artistId"] = JsonValue.CreateStringValue(ArtistId);
            if (!string.IsNullOrEmpty(AlbumId)) o["albumId"] = JsonValue.CreateStringValue(AlbumId);
            o["order"] = JsonValue.CreateNumberValue(Order);
            return o;
        }

        public static Song FromJson(JsonObject o)
        {
            return new Song
            {
                Id = o.GetNamedString("id"), Title = o.GetNamedString("title"), Artist = o.GetNamedString("artist"),
                Length = o.GetNamedString("length"), Thumb = o.GetNamedString("thumb"), Order = (int)o.GetNamedNumber("order"),
                Album = o.GetNamedString("album", ""), ArtistId = o.GetNamedString("artistId", ""), AlbumId = o.GetNamedString("albumId", "")
            };
        }

        public Song Copy(int order) { return new Song { Id = Id, Title = Title, Artist = Artist, Length = Length, Thumb = Thumb, Order = order, Album = Album, ArtistId = ArtistId, AlbumId = AlbumId }; }
    }

    /// <summary>Anything in a list that isn't a song to play from it: an album, an artist, a mix, a folder.</summary>
    public sealed class Row : INotifyPropertyChanged
    {
        private readonly Song _cover;   // a phone song whose picture stands for the row

        public string Title { get; private set; }
        public string Detail { get; private set; }
        public Brush TitleBrush { get; private set; }
        internal Item Item { get; private set; }
        /// <summary>The songs of an artist, album or folder on the phone.</summary>
        internal List<Song> Songs { get; private set; }
        private readonly string _picture;

        public object Picture { get { return _cover != null ? _cover.Picture : VideoThumb.Sized(_picture, "hq720") != null ? Ui.Bitmap(_picture, 320) : (object)_picture; } }
        public event PropertyChangedEventHandler PropertyChanged;

        internal Row(Item item, string title, string detail)
        {
            Item = item; Title = title; Detail = detail ?? ""; TitleBrush = new SolidColorBrush(Colors.White);
            _picture = string.IsNullOrEmpty(item.ThumbUrl) ? null : Song.Sized(item.ThumbUrl, 320);
        }

        internal Row(string title, string detail, List<Song> songs)
        {
            Title = title; Detail = detail; Songs = songs; TitleBrush = new SolidColorBrush(Colors.White);
            _cover = songs.Count > 0 ? songs[0] : null;
            if (_cover != null) _cover.PropertyChanged += (s, e) => { if (e.PropertyName == "Picture" && PropertyChanged != null) PropertyChanged(this, new PropertyChangedEventArgs("Picture")); };
        }
    }

    public sealed class Group
    {
        public string Title { get; internal set; }
        public List<Row> Items { get; internal set; }
    }
}
