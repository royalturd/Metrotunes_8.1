using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Threading.Tasks;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.Web.Http;

namespace MetroTunes.Audio
{
    // Windows Phone 8.1 has one background player and opens one song at a time, which leaves a gap between
    // songs. So the songs are joined here: the player gets a single endless stream of AAC frames.

    /// <summary>One song of YouTube's 128 kbps AAC (itag 140) as frames, fetched in pieces of about ten seconds.</summary>
    internal sealed class FrameSource
    {
        public const int Samples = 1024, Rate = 44100;

        private sealed class Piece { public byte[] Data; public int[] Start, Size; }

        private readonly HttpClient _http;
        private readonly Func<Task<string>> _relink;
        private readonly Dictionary<int, Task<Piece>> _pieces = new Dictionary<int, Task<Piece>>();
        private string _url;
        private long[] _offset;
        private int[] _length, _first;

        /// <summary>Frames in the song, and how many samples at the start are the encoder's own.</summary>
        public int Frames, Priming;
        public double Seconds { get { return Frames * (double)Samples / Rate; } }

        private FrameSource(HttpClient http, string url, Func<Task<string>> relink) { _http = http; _url = url; _relink = relink; }

        /// <summary>Null when the song isn't 44.1 kHz stereo in the usual layout; it is then played the plain way.</summary>
        public static async Task<FrameSource> OpenAsync(HttpClient http, string url, Func<Task<string>> relink)
        {
            var s = new FrameSource(http, url, relink);
            var head = await s.FetchAsync(0, 8192);
            int moov = Boxes.Find(head, 0, head.Length, "moov"), sidx = Boxes.Find(head, 0, head.Length, "sidx");
            if (moov < 0 || sidx < 0 || sidx + Boxes.Int(head, sidx) > head.Length) return null;
            int moovEnd = moov + Boxes.Int(head, moov), mdhd = Boxes.Path(head, moov, moovEnd, "trak", "mdia", "mdhd"), stsd = Boxes.Path(head, moov, moovEnd, "trak", "mdia", "minf", "stbl", "stsd");
            if (mdhd < 0 || stsd < 0 || Boxes.Int(head, mdhd + 20) != Rate) return null;
            // stsd: 16 bytes, then the mp4a entry with the channel count 24 bytes in
            if (Encoding.UTF8.GetString(head, stsd + 20, 4) != "mp4a" || Boxes.Short(head, stsd + 16 + 24) != 2) return null;
            var elst = Boxes.Path(head, moov, moovEnd, "trak", "edts", "elst");
            if (elst >= 0) s.Priming = Math.Max(0, Boxes.Int(head, elst + 20));

            if (head[sidx + 8] != 0) return null;
            var count = Boxes.Short(head, sidx + 30);
            long at = sidx + Boxes.Int(head, sidx) + Boxes.Int(head, sidx + 24);
            s._offset = new long[count]; s._length = new int[count]; s._first = new int[count];
            for (var i = 0; i < count; i++)
            {
                s._offset[i] = at;
                s._length[i] = Boxes.Int(head, sidx + 32 + i * 12) & 0x7FFFFFFF;
                s._first[i] = s.Frames;
                at += s._length[i];
                s.Frames += (Boxes.Int(head, sidx + 36 + i * 12) + (i == 0 ? s.Priming : 0) + Samples - 1) / Samples;
            }
            return s.Frames > 0 ? s : null;
        }

        private int PieceOf(int frame) { var i = Array.BinarySearch(_first, frame); return i >= 0 ? i : ~i - 1; }

        /// <summary>The frame without a header, or null past the end.</summary>
        public async Task<byte[]> FrameAsync(int frame, bool ahead)
        {
            if (frame < 0 || frame >= Frames) return null;
            var i = PieceOf(frame);
            var piece = await GetAsync(i);
            if (ahead)
            {
                // Two more in advance, and nothing that has been played.
                if (i + 1 < _first.Length) { var a = GetAsync(i + 1); }
                if (i + 2 < _first.Length) { var b = GetAsync(i + 2); }
                Forget(i, i + 2);
            }
            var n = frame - _first[i];
            if (n >= piece.Size.Length) return null;
            var data = new byte[piece.Size[n]];
            System.Buffer.BlockCopy(piece.Data, piece.Start[n], data, 0, data.Length);
            return data;
        }

        public void Forget(int from, int to)
        {
            lock (_pieces)
                foreach (var k in new List<int>(_pieces.Keys)) if (k < from || k > to) _pieces.Remove(k);
        }

        private Task<Piece> GetAsync(int i)
        {
            lock (_pieces)
            {
                Task<Piece> t;
                if (_pieces.TryGetValue(i, out t) && !t.IsFaulted && !t.IsCanceled) return t;
                return _pieces[i] = LoadAsync(i);
            }
        }

        private async Task<Piece> LoadAsync(int i)
        {
            var data = await FetchAsync(_offset[i], _length[i]);
            int moof = Boxes.Find(data, 0, data.Length, "moof"), trun = moof < 0 ? -1 : Boxes.Path(data, moof, moof + Boxes.Int(data, moof), "traf", "trun");
            if (trun < 0) throw new InvalidDataException("no frames in piece " + i);
            var flags = Boxes.Int(data, trun + 8) & 0xFFFFFF;
            if ((flags & 0x200) == 0) throw new InvalidDataException("no frame sizes in piece " + i);
            int count = Boxes.Int(data, trun + 12), p = trun + 16, start = moof + Boxes.Int(data, moof) + 8;
            if ((flags & 1) != 0) { start = moof + Boxes.Int(data, p); p += 4; }
            if ((flags & 4) != 0) p += 4;
            int before = (flags & 0x100) != 0 ? 4 : 0, step = 4 + before + ((flags & 0x400) != 0 ? 4 : 0) + ((flags & 0x800) != 0 ? 4 : 0);
            var piece = new Piece { Data = data, Start = new int[count], Size = new int[count] };
            for (var n = 0; n < count; n++) { piece.Start[n] = start; start += piece.Size[n] = Boxes.Int(data, p + n * step + before); }
            if (start > data.Length) throw new InvalidDataException("piece " + i + " is cut short");
            return piece;
        }

        private async Task<byte[]> FetchAsync(long from, int length)
        {
            var asked = DateTime.UtcNow;
            for (var attempt = 1; ; attempt++)
            {
                var status = 0;
                try
                {
                    using (var req = new HttpRequestMessage(HttpMethod.Get, new Uri(_url)))
                    {
                        req.Headers.TryAppendWithoutValidation("Range", "bytes=" + from + "-" + (from + length - 1));
                        using (var res = await _http.SendRequestAsync(req))
                        {
                            status = (int)res.StatusCode;
                            if (status == 206)
                            {
                                var data = (await res.Content.ReadAsBufferAsync()).ToArray();
                                var took = (DateTime.UtcNow - asked).TotalSeconds;
                                if (took > 3) Log.Write("slow: " + length / 1024 + " KB in " + took.ToString("0.0") + " s");
                                return data;
                            }
                        }
                    }
                }
                catch (Exception ex) { if (attempt >= 5) throw; Log.Write("piece: 0x" + ex.HResult.ToString("X8")); }
                if (attempt >= 5) throw new Exception("HTTP " + status + " for a piece of the song");
                await Task.Delay(400 * attempt);
                if (status == 403 || status == 410) { Log.Write("link ran out, getting another"); _url = await _relink() ?? _url; }
            }
        }
    }

    /// <summary>Just enough of the MP4 format.</summary>
    internal static class Boxes
    {
        public static int Int(byte[] b, int p) { return b[p] << 24 | b[p + 1] << 16 | b[p + 2] << 8 | b[p + 3]; }
        public static int Short(byte[] b, int p) { return b[p] << 8 | b[p + 1]; }

        public static int Find(byte[] b, int at, int end, string name)
        {
            while (at + 8 <= end)
            {
                if (b[at + 4] == name[0] && b[at + 5] == name[1] && b[at + 6] == name[2] && b[at + 7] == name[3]) return at;
                var size = Int(b, at);
                if (size < 8) return -1;
                at += size;
            }
            return -1;
        }

        /// <summary>A box inside the box at the given place, by names.</summary>
        public static int Path(byte[] b, int at, int end, params string[] names)
        {
            foreach (var name in names)
            {
                var inside = Find(b, at + 8, Math.Min(end, b.Length), name);
                if (inside < 0) return -1;
                at = inside;
                end = at + Int(b, at);
            }
            return at;
        }

        /// <summary>The frames of a plain (not fragmented) MP4 file with one sound track.</summary>
        public static List<byte[]> Frames(byte[] b)
        {
            int moov = Find(b, 0, b.Length, "moov"), end = moov + Int(b, moov);
            int size = Path(b, moov, end, "trak", "mdia", "minf", "stbl", "stsz"), chunk = Path(b, moov, end, "trak", "mdia", "minf", "stbl", "stsc"), offset = Path(b, moov, end, "trak", "mdia", "minf", "stbl", "stco");
            int same = Int(b, size + 12), count = Int(b, size + 16), rules = Int(b, chunk + 12), chunks = Int(b, offset + 12), rule = 0, n = 0;
            var frames = new List<byte[]>(count);
            for (var c = 1; c <= chunks; c++)
            {
                while (rule + 1 < rules && Int(b, chunk + 16 + (rule + 1) * 12) <= c) rule++;
                var at = Int(b, offset + 16 + (c - 1) * 4);
                for (var i = Int(b, chunk + 20 + rule * 12); i > 0 && n < count; i--, n++)
                {
                    var f = new byte[same != 0 ? same : Int(b, size + 20 + n * 4)];
                    System.Buffer.BlockCopy(b, at, f, 0, f.Length);
                    at += f.Length;
                    frames.Add(f);
                }
            }
            return frames;
        }

        /// <summary>Puts an ADTS header (AAC-LC, 44.1 kHz, stereo) in front of a frame.</summary>
        public static byte[] Adts(byte[] frame)
        {
            var n = frame.Length + 7;
            var b = new byte[n];
            b[0] = 0xFF; b[1] = 0xF1; b[2] = 0x50; b[3] = (byte)(0x80 | n >> 11); b[4] = (byte)(n >> 3); b[5] = (byte)((n & 7) << 5 | 0x1F); b[6] = 0xFC;
            System.Buffer.BlockCopy(frame, 0, b, 7, frame.Length);
            return b;
        }
    }

    /// <summary>Blends the end of one song with the start of the next: decode both, mix, encode again.</summary>
    internal static class Blend
    {
        private const int Before = 8, After = 4, Samples = FrameSource.Samples;

        /// <summary>Frames that replace "count" frames of a from "aFrom" on; b goes on at bFrom + count.</summary>
        public static async Task<byte[][]> MakeAsync(FrameSource a, int aFrom, FrameSource b, int bFrom, int count)
        {
            var folder = ApplicationData.Current.TemporaryFolder;
            var one = await DecodeAsync(folder, "blend-a", a, aFrom - Before, count + Before + After);
            var two = await DecodeAsync(folder, "blend-b", b, bFrom - Math.Min(bFrom, Before), count + Math.Min(bFrom, Before) + After);
            var mixed = await folder.CreateFileAsync("blend.wav", CreationCollisionOption.ReplaceExisting);
            await Task.Run(() => MixAsync(one, two, mixed, Math.Min(bFrom, Before), count));
            var profile = MediaEncodingProfile.CreateM4a(AudioEncodingQuality.High);
            profile.Audio = AudioEncodingProperties.CreateAac(FrameSource.Rate, 2, 192000);
            var coded = await TranscodeAsync(mixed, await folder.CreateFileAsync("blend.m4a", CreationCollisionOption.ReplaceExisting), profile);
            var frames = Boxes.Frames((await FileIO.ReadBufferAsync(coded)).ToArray());
            // The phone's encoder adds nothing in front: frame n holds samples n * 1024 on (measured, to the sample).
            if (frames.Count < Before + count) throw new InvalidDataException("blend too short: " + frames.Count + " frames");
#if TEST
            foreach (var f in new[] { one, two, mixed, coded }) await f.CopyAsync(ApplicationData.Current.LocalFolder, f.Name, NameCollisionOption.ReplaceExisting);
            Log.Write("blend from frames " + aFrom + " and " + bFrom + ", " + count + " long, " + frames.Count + " coded");
#endif
            return frames.GetRange(Before, count).ToArray();
        }

        private static async Task<StorageFile> DecodeAsync(StorageFolder folder, string name, FrameSource song, int from, int count)
        {
            var coded = await folder.CreateFileAsync(name + ".aac", CreationCollisionOption.ReplaceExisting);
            using (var to = await coded.OpenStreamForWriteAsync())
                for (var i = 0; i < count; i++)
                {
                    var f = await song.FrameAsync(from + i, false);
                    if (f == null) break;
                    f = Boxes.Adts(f);
                    await to.WriteAsync(f, 0, f.Length);
                }
            var profile = MediaEncodingProfile.CreateWav(AudioEncodingQuality.High);
            profile.Audio = AudioEncodingProperties.CreatePcm(FrameSource.Rate, 2, 16);
            return await TranscodeAsync(coded, await folder.CreateFileAsync(name + ".wav", CreationCollisionOption.ReplaceExisting), profile);
        }

        private static async Task<StorageFile> TranscodeAsync(StorageFile from, StorageFile to, MediaEncodingProfile profile)
        {
            var prepared = await new MediaTranscoder().PrepareFileTranscodeAsync(from, to, profile);
            if (!prepared.CanTranscode) throw new Exception("can't convert " + from.Name + ": " + prepared.FailureReason);
            await prepared.TranscodeAsync();
            return to;
        }

        private static async Task MixAsync(StorageFile a, StorageFile b, StorageFile mixed, int lead, int count)
        {
            using (Stream one = await a.OpenStreamForReadAsync(), two = await b.OpenStreamForReadAsync(), to = await mixed.OpenStreamForWriteAsync())
            {
                ToData(one); ToData(two);
                two.Position += lead * Samples * 4;
                var total = (Before + count + After) * Samples;
                WriteHeader(to, total * 4);
                byte[] x = new byte[Samples * 4], y = new byte[Samples * 4];
                double length = count * Samples;
                for (var f = -Before; f < count + After; f++)
                {
                    Fill(one, x);
                    if (f >= 0) Fill(two, y); else Array.Clear(y, 0, y.Length);
                    for (var i = 0; i < Samples; i++)
                    {
                        // Equal power: neither a dip nor a bump in the middle.
                        var t = Math.Max(0, Math.Min(1, (f * Samples + i) / length)) * Math.PI / 2;
                        double down = Math.Cos(t), up = Math.Sin(t);
                        for (var c = 0; c < 4; c += 2)
                        {
                            var p = i * 4 + c;
                            var v = (short)(x[p] | x[p + 1] << 8) * down + (short)(y[p] | y[p + 1] << 8) * up;
                            var w = (short)Math.Max(-32768, Math.Min(32767, v));
                            x[p] = (byte)w; x[p + 1] = (byte)(w >> 8);
                        }
                    }
                    to.Write(x, 0, x.Length);
                }
            }
        }

        private static void Fill(Stream s, byte[] b)
        {
            int got = 0, n;
            while (got < b.Length && (n = s.Read(b, got, b.Length - got)) > 0) got += n;
            Array.Clear(b, got, b.Length - got);
        }

        /// <summary>Goes to the sound in a WAV file.</summary>
        private static void ToData(Stream s)
        {
            var h = new byte[8];
            s.Position = 12;
            while (s.Read(h, 0, 8) == 8)
            {
                if (h[0] == 'd' && h[1] == 'a' && h[2] == 't' && h[3] == 'a') return;
                s.Position += BitConverter.ToInt32(h, 4);
            }
            throw new InvalidDataException("no sound in the WAV file");
        }

        private static void WriteHeader(Stream s, int bytes)
        {
            using (var m = new MemoryStream())
            using (var w = new BinaryWriter(m))
            {
                w.Write(Encoding.UTF8.GetBytes("RIFF")); w.Write(36 + bytes); w.Write(Encoding.UTF8.GetBytes("WAVEfmt ")); w.Write(16);
                w.Write((short)1); w.Write((short)2); w.Write(FrameSource.Rate); w.Write(FrameSource.Rate * 4); w.Write((short)4); w.Write((short)16);
                w.Write(Encoding.UTF8.GetBytes("data")); w.Write(bytes); w.Flush();
                var b = m.ToArray();
                s.Write(b, 0, b.Length);
            }
        }
    }

    /// <summary>The endless stream: parts of songs and blends one after another.</summary>
    internal sealed class JoinedStream
    {
        internal sealed class Entry
        {
            public int Index;            // in the queue
            public string Id;
            public FrameSource Source;
            public int Base;             // where the song's frame 0 is (or would be) in the stream
            public int Shown;            // from this frame on it counts as the one playing
        }

        private sealed class Part { public int Start, Count, From; public FrameSource Source; public byte[][] Blend; public int End { get { return Start + Count; } } }

        private readonly object _gate = new object();
        private readonly List<Part> _parts = new List<Part>();
        private readonly List<Entry> _entries = new List<Entry>();
        private int _cursor;
        private bool _stopped;

        public readonly MediaStreamSource Media;
        /// <summary>A frame that could not be had: the song can't go on.</summary>
        public event EventHandler Broken;
        /// <summary>Asked at the very end of the last song: is another one about to be added?</summary>
        public Func<Task> Waiting;

        public JoinedStream(int index, string id, FrameSource source, double from)
        {
            var skip = source.Priming / FrameSource.Samples;
            _parts.Add(new Part { Start = 0, Count = source.Frames, From = 0, Source = source });
            _entries.Add(new Entry { Index = index, Id = id, Source = source });
            _cursor = Math.Max(skip, Math.Min(source.Frames - 1, ToFrame(from)));
            Media = new MediaStreamSource(new AudioStreamDescriptor(AudioEncodingProperties.CreateAacAdts(FrameSource.Rate, 2, 128000)));
            Media.CanSeek = true;
            Media.Duration = TimeSpan.FromHours(24);
            Media.BufferTime = TimeSpan.FromSeconds(1);
            Media.Starting += (s, e) =>
            {
                if (e.Request.StartPosition.HasValue)
                {
                    lock (_gate)
                    {
                        if (e.Request.StartPosition.Value > TimeSpan.Zero) _cursor = Math.Max(0, Math.Min(_parts[_parts.Count - 1].End - 1, ToFrame(e.Request.StartPosition.Value.TotalSeconds)));
                        e.Request.SetActualStartPosition(ToTime(_cursor));
                    }
                }
            };
            Media.SampleRequested += OnSample;
            Media.Closed += (s, e) => { _stopped = true; if (e.Request.Reason != MediaStreamSourceClosedReason.Done) Log.Write("stream closed: " + e.Request.Reason); };
        }

        public static int ToFrame(double seconds) { return (int)(seconds * FrameSource.Rate / FrameSource.Samples); }
        public static TimeSpan ToTime(int frame) { return TimeSpan.FromTicks(frame * 10000000L * FrameSource.Samples / FrameSource.Rate); }
        public void Stop() { _stopped = true; }

        public Entry Last { get { lock (_gate) return _entries[_entries.Count - 1]; } }

        /// <summary>The song heard at a place in the stream.</summary>
        public Entry At(TimeSpan position)
        {
            var frame = ToFrame(position.TotalSeconds);
            lock (_gate)
            {
                for (var i = _entries.Count - 1; i > 0; i--) if (frame >= _entries[i].Shown) return _entries[i];
                return _entries[0];
            }
        }

        /// <summary>Adds the song that comes after the last one, blended over so many frames (0: just behind it).</summary>
        public async Task<bool> AddAsync(int index, string id, FrameSource next, int blend)
        {
            var last = Last;
            var skip = next.Priming / FrameSource.Samples;
            var end = last.Source.Frames;
            blend = Math.Min(blend, Math.Min(end, next.Frames) / 3);
            byte[][] mixed = null;
            if (blend > 0)
            {
                try { mixed = await Blend.MakeAsync(last.Source, end - blend, next, skip, blend); }
                catch (Exception ex) { Log.Write("no blend: 0x" + ex.HResult.ToString("X8") + " " + ex.Message); }
            }
            lock (_gate)
            {
                if (_stopped || _entries[_entries.Count - 1] != last) return false;
                var tail = _parts[_parts.Count - 1];
                if (mixed != null && _cursor < tail.End - blend)
                {
                    tail.Count -= blend;
                    _parts.Add(new Part { Start = tail.End, Count = blend, Blend = mixed });
                }
                else { blend = 0; if (_cursor > tail.End) return false; }
                var at = _parts[_parts.Count - 1].End;
                _parts.Add(new Part { Start = at, Count = next.Frames - skip - blend, From = skip + blend, Source = next });
                _entries.Add(new Entry { Index = index, Id = id, Source = next, Base = at - skip - blend, Shown = at - blend / 2 });
                // Parts and songs long gone.
                while (_parts.Count > 1 && _parts[0].End < _cursor - 2000 && _entries.Count > 2) { _parts.RemoveAt(0); }
                while (_entries.Count > 3) _entries.RemoveAt(0);
                return true;
            }
        }

        /// <summary>Takes the coming song out again (the queue changed). False when it is too late.</summary>
        public bool DropNext(Entry current)
        {
            lock (_gate)
            {
                var last = _entries[_entries.Count - 1];
                if (last == current || _entries.Count < 2) return true;
                var part = _parts.FindIndex(p => p.Source == last.Source && p.Start >= last.Base);
                if (part < 1) return false;
                if (_parts[part - 1].Blend != null) part--;
                if (_cursor >= _parts[part].Start) return false;
                _parts.RemoveRange(part, _parts.Count - part);
                var tail = _parts[_parts.Count - 1];
                tail.Count = tail.Source.Frames - tail.From;
                _entries.RemoveAt(_entries.Count - 1);
                return true;
            }
        }

        private async void OnSample(MediaStreamSource sender, MediaStreamSourceSampleRequestedEventArgs e)
        {
            var request = e.Request;
            var deferral = request.GetDeferral();
            try
            {
                for (var tries = 0; tries < 2; tries++)
                {
                    Part part; int at;
                    lock (_gate) { at = _cursor; part = _parts.Find(p => at >= p.Start && at < p.End); }
                    if (part == null)
                    {
                        if (Waiting != null && tries == 0) { await Waiting(); continue; }
                        break;   // the end: no sample
                    }
                    var frame = part.Blend != null ? part.Blend[at - part.Start] : await part.Source.FrameAsync(part.From + at - part.Start, true);
                    if (frame == null) { lock (_gate) if (_cursor == at) _cursor = part.End; tries--; continue; }
                    var sample = MediaStreamSample.CreateFromBuffer(Boxes.Adts(frame).AsBuffer(), ToTime(at));
                    sample.Duration = ToTime(1);
                    sample.KeyFrame = true;
                    lock (_gate) if (_cursor == at) _cursor = at + 1;
                    request.Sample = sample;
                    break;
                }
            }
            catch (Exception ex)
            {
                Log.Write("stream broke: 0x" + ex.HResult.ToString("X8") + " " + ex.Message);
                if (!_stopped && Broken != null) Broken(this, EventArgs.Empty);
            }
            deferral.Complete();
        }
    }
}
