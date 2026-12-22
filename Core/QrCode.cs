using System;
using System.Collections.Generic;
using System.Text;

namespace MetroTunes.Core
{
    /// <summary>
    /// Minimal QR Code encoder (ISO/IEC 18004): byte mode, error correction level M,
    /// versions 1 to 10 (up to 213 bytes), mask chosen by the standard penalty score.
    /// Pure C#, no dependencies, so it works under .NET Native on build 15063.
    /// Follows Project Nayuki's reference "QR Code generator library" (MIT) step by step.
    /// </summary>
    public sealed class QrCode
    {
        private const int MaxVersion = 10;
        private const int FormatBitsM = 0;   // level M in the format information

        // Index = version; level M only.
        private static readonly int[] EccPerBlock = { -1, 10, 16, 26, 18, 24, 16, 18, 22, 22, 26 };
        private static readonly int[] NumBlocks = { -1, 1, 1, 1, 2, 2, 4, 4, 4, 5, 5 };

        public int Version { get; }
        public int Size { get; }
        public int Mask { get; private set; }

        private readonly bool[,] _modules;    // [y, x], true = dark
        private readonly bool[,] _isFunction;

        /// <summary>True if the module at (x, y) is dark. Outside the symbol: light.</summary>
        public bool this[int x, int y] => x >= 0 && x < Size && y >= 0 && y < Size && _modules[y, x];

        /// <summary>Encodes text as UTF-8 in byte mode. Throws if it does not fit in version 10-M.</summary>
        public static QrCode EncodeText(string text) => EncodeBytes(Encoding.UTF8.GetBytes(text ?? ""));

        public static QrCode EncodeBytes(byte[] data)
        {
            int version = 1;
            int usedBits = 0;
            for (; ; version++)
            {
                if (version > MaxVersion) throw new ArgumentException("data too long for a QR code");
                usedBits = 4 + CharCountBits(version) + data.Length * 8;
                if (usedBits <= NumDataCodewords(version) * 8) break;
            }

            var bb = new List<bool>();
            AppendBits(bb, 0x4, 4);                                // byte mode
            AppendBits(bb, data.Length, CharCountBits(version));
            foreach (var b in data) AppendBits(bb, b, 8);

            int capacity = NumDataCodewords(version) * 8;
            AppendBits(bb, 0, Math.Min(4, capacity - bb.Count));   // terminator
            AppendBits(bb, 0, (8 - bb.Count % 8) % 8);             // byte align
            for (int pad = 0xEC; bb.Count < capacity; pad ^= 0xEC ^ 0x11) AppendBits(bb, pad, 8);

            var codewords = new byte[bb.Count / 8];
            for (int i = 0; i < bb.Count; i++)
                if (bb[i]) codewords[i >> 3] |= (byte)(1 << (7 - (i & 7)));

            return new QrCode(version, codewords);
        }

        private QrCode(int version, byte[] dataCodewords)
        {
            Version = version;
            Size = version * 4 + 17;
            _modules = new bool[Size, Size];
            _isFunction = new bool[Size, Size];

            DrawFunctionPatterns();
            DrawCodewords(AddEccAndInterleave(dataCodewords));

            int best = 0, minPenalty = int.MaxValue;
            for (int m = 0; m < 8; m++)
            {
                ApplyMask(m);
                DrawFormatBits(m);
                int p = Penalty();
                if (p < minPenalty) { best = m; minPenalty = p; }
                ApplyMask(m);   // XOR: undoes it
            }
            Mask = best;
            ApplyMask(best);
            DrawFormatBits(best);
        }

        // ---------------------------------------------------------------- function patterns

        private void DrawFunctionPatterns()
        {
            for (int i = 0; i < Size; i++)
            {
                SetFunction(6, i, i % 2 == 0);
                SetFunction(i, 6, i % 2 == 0);
            }
            DrawFinder(3, 3);
            DrawFinder(Size - 4, 3);
            DrawFinder(3, Size - 4);

            var pos = AlignmentPositions();
            int n = pos.Length;
            for (int i = 0; i < n; i++)
                for (int j = 0; j < n; j++)
                    if (!((i == 0 && j == 0) || (i == 0 && j == n - 1) || (i == n - 1 && j == 0)))
                        DrawAlignment(pos[i], pos[j]);

            DrawFormatBits(0);   // reserve the area; redrawn after masking
            DrawVersion();
        }

        private void DrawFinder(int x, int y)
        {
            for (int dy = -4; dy <= 4; dy++)
                for (int dx = -4; dx <= 4; dx++)
                {
                    int dist = Math.Max(Math.Abs(dx), Math.Abs(dy));
                    int xx = x + dx, yy = y + dy;
                    if (xx >= 0 && xx < Size && yy >= 0 && yy < Size)
                        SetFunction(xx, yy, dist != 2 && dist != 4);
                }
        }

        private void DrawAlignment(int x, int y)
        {
            for (int dy = -2; dy <= 2; dy++)
                for (int dx = -2; dx <= 2; dx++)
                    SetFunction(x + dx, y + dy, Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1);
        }

        private int[] AlignmentPositions()
        {
            if (Version == 1) return new int[0];
            int n = Version / 7 + 2;
            int step = (Version * 4 + n * 2 + 1) / (n * 2 - 2) * 2;
            var result = new int[n];
            result[0] = 6;
            for (int i = n - 1, pos = Size - 7; i >= 1; i--, pos -= step) result[i] = pos;
            return result;
        }

        private void DrawFormatBits(int mask)
        {
            int data = FormatBitsM << 3 | mask;
            int rem = data;
            for (int i = 0; i < 10; i++) rem = (rem << 1) ^ ((rem >> 9) * 0x537);
            int bits = (data << 10 | rem) ^ 0x5412;

            for (int i = 0; i <= 5; i++) SetFunction(8, i, Bit(bits, i));
            SetFunction(8, 7, Bit(bits, 6));
            SetFunction(8, 8, Bit(bits, 7));
            SetFunction(7, 8, Bit(bits, 8));
            for (int i = 9; i < 15; i++) SetFunction(14 - i, 8, Bit(bits, i));

            for (int i = 0; i < 8; i++) SetFunction(Size - 1 - i, 8, Bit(bits, i));
            for (int i = 8; i < 15; i++) SetFunction(8, Size - 15 + i, Bit(bits, i));
            SetFunction(8, Size - 8, true);   // dark module
        }

        private void DrawVersion()
        {
            if (Version < 7) return;
            int rem = Version;
            for (int i = 0; i < 12; i++) rem = (rem << 1) ^ ((rem >> 11) * 0x1F25);
            int bits = Version << 12 | rem;
            for (int i = 0; i < 18; i++)
            {
                bool bit = Bit(bits, i);
                int a = Size - 11 + i % 3, b = i / 3;
                SetFunction(a, b, bit);
                SetFunction(b, a, bit);
            }
        }

        private void SetFunction(int x, int y, bool dark)
        {
            _modules[y, x] = dark;
            _isFunction[y, x] = true;
        }

        // ---------------------------------------------------------------- data

        private byte[] AddEccAndInterleave(byte[] data)
        {
            int numBlocks = NumBlocks[Version];
            int eccLen = EccPerBlock[Version];
            int raw = NumRawDataModules(Version) / 8;
            int numShort = numBlocks - raw % numBlocks;
            int shortLen = raw / numBlocks;

            var divisor = RsDivisor(eccLen);
            var blocks = new List<byte[]>();
            for (int i = 0, k = 0; i < numBlocks; i++)
            {
                int datLen = shortLen - eccLen + (i < numShort ? 0 : 1);
                var dat = new byte[datLen];
                Array.Copy(data, k, dat, 0, datLen);
                k += datLen;
                var ecc = RsRemainder(dat, divisor);
                // Short blocks get a placeholder byte so all blocks line up; it is skipped below.
                var block = new byte[shortLen + 1];
                Array.Copy(dat, block, datLen);
                Array.Copy(ecc, 0, block, shortLen + 1 - eccLen, eccLen);
                blocks.Add(block);
            }

            var result = new List<byte>(raw);
            for (int i = 0; i < shortLen + 1; i++)
                for (int j = 0; j < blocks.Count; j++)
                    if (i != shortLen - eccLen || j >= numShort)
                        result.Add(blocks[j][i]);
            return result.ToArray();
        }

        private void DrawCodewords(byte[] data)
        {
            int i = 0;
            for (int right = Size - 1; right >= 1; right -= 2)
            {
                if (right == 6) right = 5;   // skip the vertical timing column
                for (int vert = 0; vert < Size; vert++)
                {
                    for (int j = 0; j < 2; j++)
                    {
                        int x = right - j;
                        bool upward = ((right + 1) & 2) == 0;
                        int y = upward ? Size - 1 - vert : vert;
                        if (!_isFunction[y, x] && i < data.Length * 8)
                        {
                            _modules[y, x] = Bit(data[i >> 3], 7 - (i & 7));
                            i++;
                        }
                        // Remainder bits (if any) stay light.
                    }
                }
            }
        }

        private void ApplyMask(int mask)
        {
            for (int y = 0; y < Size; y++)
                for (int x = 0; x < Size; x++)
                {
                    bool invert;
                    switch (mask)
                    {
                        case 0: invert = (x + y) % 2 == 0; break;
                        case 1: invert = y % 2 == 0; break;
                        case 2: invert = x % 3 == 0; break;
                        case 3: invert = (x + y) % 3 == 0; break;
                        case 4: invert = (x / 3 + y / 2) % 2 == 0; break;
                        case 5: invert = x * y % 2 + x * y % 3 == 0; break;
                        case 6: invert = (x * y % 2 + x * y % 3) % 2 == 0; break;
                        default: invert = ((x + y) % 2 + x * y % 3) % 2 == 0; break;
                    }
                    if (invert && !_isFunction[y, x]) _modules[y, x] = !_modules[y, x];
                }
        }

        // ---------------------------------------------------------------- penalty (mask choice)

        private int Penalty()
        {
            int result = 0;
            var history = new int[7];

            for (int y = 0; y < Size; y++)
            {
                bool runColor = false;
                int run = 0;
                Array.Clear(history, 0, 7);
                for (int x = 0; x < Size; x++)
                {
                    if (_modules[y, x] == runColor)
                    {
                        run++;
                        if (run == 5) result += 3;
                        else if (run > 5) result++;
                    }
                    else
                    {
                        AddHistory(run, history);
                        if (!runColor) result += CountFinderLike(history) * 40;
                        runColor = _modules[y, x];
                        run = 1;
                    }
                }
                result += TerminateAndCount(runColor, run, history) * 40;
            }

            for (int x = 0; x < Size; x++)
            {
                bool runColor = false;
                int run = 0;
                Array.Clear(history, 0, 7);
                for (int y = 0; y < Size; y++)
                {
                    if (_modules[y, x] == runColor)
                    {
                        run++;
                        if (run == 5) result += 3;
                        else if (run > 5) result++;
                    }
                    else
                    {
                        AddHistory(run, history);
                        if (!runColor) result += CountFinderLike(history) * 40;
                        runColor = _modules[y, x];
                        run = 1;
                    }
                }
                result += TerminateAndCount(runColor, run, history) * 40;
            }

            for (int y = 0; y < Size - 1; y++)
                for (int x = 0; x < Size - 1; x++)
                {
                    bool c = _modules[y, x];
                    if (c == _modules[y, x + 1] && c == _modules[y + 1, x] && c == _modules[y + 1, x + 1]) result += 3;
                }

            int dark = 0;
            foreach (var m in _modules) if (m) dark++;
            int total = Size * Size;
            int k = (Math.Abs(dark * 20 - total * 10) + total - 1) / total - 1;
            result += k * 10;
            return result;
        }

        private int CountFinderLike(int[] h)
        {
            int n = h[1];
            bool core = n > 0 && h[2] == n && h[3] == n * 3 && h[4] == n && h[5] == n;
            return (core && h[0] >= n * 4 && h[6] >= n ? 1 : 0) + (core && h[6] >= n * 4 && h[0] >= n ? 1 : 0);
        }

        private int TerminateAndCount(bool runColor, int run, int[] h)
        {
            if (runColor)
            {
                AddHistory(run, h);
                run = 0;
            }
            run += Size;   // light border after the last run
            AddHistory(run, h);
            return CountFinderLike(h);
        }

        private void AddHistory(int run, int[] h)
        {
            if (h[0] == 0) run += Size;   // light border before the first run
            Array.Copy(h, 0, h, 1, 6);
            h[0] = run;
        }

        // ---------------------------------------------------------------- tables and maths

        private static int CharCountBits(int version) => version <= 9 ? 8 : 16;

        private static int NumRawDataModules(int ver)
        {
            int result = (16 * ver + 128) * ver + 64;
            if (ver >= 2)
            {
                int n = ver / 7 + 2;
                result -= (25 * n - 10) * n - 55;
                if (ver >= 7) result -= 36;
            }
            return result;
        }

        private static int NumDataCodewords(int ver) => NumRawDataModules(ver) / 8 - EccPerBlock[ver] * NumBlocks[ver];

        private static byte[] RsDivisor(int degree)
        {
            var result = new byte[degree];
            result[degree - 1] = 1;
            int root = 1;
            for (int i = 0; i < degree; i++)
            {
                for (int j = 0; j < degree; j++)
                {
                    result[j] = (byte)GfMul(result[j], root);
                    if (j + 1 < degree) result[j] ^= result[j + 1];
                }
                root = GfMul(root, 0x02);
            }
            return result;
        }

        private static byte[] RsRemainder(byte[] data, byte[] divisor)
        {
            var result = new byte[divisor.Length];
            foreach (var b in data)
            {
                int factor = b ^ result[0];
                Array.Copy(result, 1, result, 0, result.Length - 1);
                result[result.Length - 1] = 0;
                for (int i = 0; i < result.Length; i++) result[i] ^= (byte)GfMul(divisor[i], factor);
            }
            return result;
        }

        private static int GfMul(int x, int y)
        {
            int z = 0;
            for (int i = 7; i >= 0; i--)
            {
                z = (z << 1) ^ ((z >> 7) * 0x11D);
                z ^= ((y >> i) & 1) * x;
            }
            return z;
        }

        private static void AppendBits(List<bool> bb, int val, int len)
        {
            for (int i = len - 1; i >= 0; i--) bb.Add(((val >> i) & 1) != 0);
        }

        private static bool Bit(int x, int i) => ((x >> i) & 1) != 0;
    }
}
