using System;
using System.IO;
using System.Text;

namespace MetroTunes
{
    /// <summary>
    /// The cover inside a music file: ID3v2 (mp3) or MP4 (m4a). Windows Phone 8.1 only gives an icon for
    /// these. Reads just the parts it needs and skips the rest. Null when there is no cover.
    /// </summary>
    internal static class CoverArt
    {
        private const int Largest = 8 * 1024 * 1024;

        public static byte[] Read(Stream file)
        {
            var head = Take(file, 10);
            if (head == null) return null;
            if (head[0] == 'I' && head[1] == 'D' && head[2] == '3') return Id3(file, head);
            if (head[4] == 'f' && head[5] == 't' && head[6] == 'y' && head[7] == 'p') return Mp4(file, 0, file.Length, 0);
            return null;
        }

        private static byte[] Take(Stream s, int count)
        {
            var b = new byte[count];
            int got = 0, n;
            while (got < count && (n = s.Read(b, got, count - got)) > 0) got += n;
            return got == count ? b : null;
        }

        private static int Seven(byte[] b, int p) { return (b[p] & 127) << 21 | (b[p + 1] & 127) << 14 | (b[p + 2] & 127) << 7 | (b[p + 3] & 127); }
        private static long Four(byte[] b, int p) { return (long)b[p] << 24 | (long)b[p + 1] << 16 | (long)b[p + 2] << 8 | b[p + 3]; }

        private static byte[] Id3(Stream s, byte[] head)
        {
            int version = head[3], flags = head[5], header = version == 2 ? 6 : 10;
            long at = 10, end = 10 + Seven(head, 6);
            if ((flags & 0x40) != 0 && version > 2)
            {
                var x = Take(s, 4);
                if (x == null) return null;
                at += version == 4 ? Seven(x, 0) : 4 + Four(x, 0);
            }
            while (at + header < end)
            {
                s.Position = at;
                var h = Take(s, header);
                if (h == null || h[0] == 0) return null;
                var id = Encoding.UTF8.GetString(h, 0, version == 2 ? 3 : 4);
                var size = version == 2 ? h[3] << 16 | h[4] << 8 | h[5] : version == 4 ? Seven(h, 4) : Four(h, 4);
                if (size <= 0 || at + header + size > end) return null;
                if ((id == "APIC" || id == "PIC") && size < Largest)
                {
                    var b = Take(s, (int)size);
                    if (b == null) return null;
                    // Unsynchronised: a zero was put after every FF.
                    if ((version < 4 && (flags & 0x80) != 0) || (version == 4 && (h[9] & 2) != 0)) b = Join(b);
                    return Picture(b, version == 2);
                }
                at += header + size;
            }
            return null;
        }

        private static byte[] Join(byte[] b)
        {
            var o = new byte[b.Length];
            var n = 0;
            for (var i = 0; i < b.Length; i++) { o[n++] = b[i]; if (b[i] == 0xFF && i + 1 < b.Length && b[i + 1] == 0) i++; }
            Array.Resize(ref o, n);
            return o;
        }

        /// <summary>Skips the type and description in front of the picture by looking for a JPEG or PNG start.</summary>
        private static byte[] Picture(byte[] b, bool old)
        {
            for (var i = old ? 5 : 3; i + 3 < b.Length; i++)
                if ((b[i] == 0xFF && b[i + 1] == 0xD8 && b[i + 2] == 0xFF) || (b[i] == 0x89 && b[i + 1] == 'P' && b[i + 2] == 'N' && b[i + 3] == 'G'))
                {
                    var o = new byte[b.Length - i];
                    Array.Copy(b, i, o, 0, o.Length);
                    return o;
                }
            return null;
        }

        /// <summary>moov / udta / meta / ilst / covr / data</summary>
        private static byte[] Mp4(Stream s, long at, long end, int depth)
        {
            var path = new[] { "moov", "udta", "meta", "ilst", "covr", "data" };
            while (at + 8 <= end)
            {
                s.Position = at;
                var h = Take(s, 8);
                if (h == null) return null;
                long size = Four(h, 0), header = 8;
                if (size == 1) { var x = Take(s, 8); if (x == null) return null; size = Four(x, 0) << 32 | Four(x, 4); header = 16; }
                else if (size == 0) size = end - at;
                if (size < header || at + size > end) return null;
                if (Encoding.UTF8.GetString(h, 4, 4) == path[depth])
                {
                    if (depth == 5)
                    {
                        if (size <= header + 8 || size > Largest) return null;
                        s.Position = at + header + 8;
                        return Take(s, (int)(size - header - 8));
                    }
                    return Mp4(s, at + header + (path[depth] == "meta" ? 4 : 0), at + size, depth + 1);
                }
                at += size;
            }
            return null;
        }
    }
}
