using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AliceGearAssistant.Launcher
{
    /// <summary>UnityFS 容器 + 序列化文件，只认界面图片用得到的部分（Unity 2022.3）。</summary>
    sealed class UnityBundle
    {
        readonly byte[] file;
        readonly List<(long from, int size, int at, int packed, int kind)> blocks = new List<(long, int, int, int, int)>();
        readonly Dictionary<int, byte[]> open = new Dictionary<int, byte[]>();
        readonly Dictionary<string, (long at, long size)> nodes = new Dictionary<string, (long, long)>();
        readonly Dictionary<string, SpriteInfo> sprites = new Dictionary<string, SpriteInfo>();
        readonly Dictionary<string, long> textures = new Dictionary<string, long>();
        readonly Dictionary<long, (string name, long at, int size)> texAt = new Dictionary<long, (string, long, int)>();
        readonly Dictionary<long, Pixels> decoded = new Dictionary<long, Pixels>();

        public static int HeaderEnd(byte[] b) => Array.IndexOf(b, (byte)0, Array.IndexOf(b, (byte)0, 12) + 1) + 1;

        public UnityBundle(byte[] data)
        {
            file = data;
            if (Encoding.ASCII.GetString(file, 0, 7) != "UnityFS") throw new InvalidDataException("不是 UnityFS");
            var p = HeaderEnd(file);
            long total = Big(file, p, 8); int packed = (int)Big(file, p + 8, 4), full = (int)Big(file, p + 12, 4), flags = (int)Big(file, p + 16, 4);
            if (total != file.Length) throw new InvalidDataException("长度对不上，格式可能变了");
            p = p + 20 + 15 & ~15;
            var info = Unpack(file, p, packed, full, flags & 63);
            p += packed;
            if ((flags & 0x200) != 0) p = p + 15 & ~15;
            var q = 16; long from = 0;
            for (int i = 0, n = (int)Big(info, (q += 4) - 4, 4); i < n; i++, q += 10)
            {
                int size = (int)Big(info, q, 4), pk = (int)Big(info, q + 4, 4);
                blocks.Add((from, size, p, pk, (int)Big(info, q + 8, 2) & 63));
                from += size; p += pk;
            }
            for (int i = 0, n = (int)Big(info, (q += 4) - 4, 4); i < n; i++)
            {
                var e = Array.IndexOf(info, (byte)0, q + 20);
                nodes[Encoding.UTF8.GetString(info, q + 20, e - q - 20)] = (Big(info, q, 8), Big(info, q + 8, 8));
                q = e + 1;
            }
            foreach (var n in nodes.Where(n => !n.Key.EndsWith(".resS") && !n.Key.EndsWith(".resource") && !n.Key.Contains("/")).ToList()) Index(n.Value.at);
        }

        static long Big(byte[] b, int at, int n) { long v = 0; for (var i = 0; i < n; i++) v = v << 8 | b[at + i]; return v; }

        static byte[] Unpack(byte[] src, int at, int packed, int size, int kind)
        {
            var dst = new byte[size];
            if (kind == 0) { Buffer.BlockCopy(src, at, dst, 0, size); return dst; }
            if (kind != 2 && kind != 3) throw new InvalidDataException("没见过的压缩方式 " + kind);
            int s = at, end = at + packed, d = 0;
            while (s < end)
            {
                int token = src[s++], len = token >> 4;
                if (len == 15) { int x; do { x = src[s++]; len += x; } while (x == 255); }
                Buffer.BlockCopy(src, s, dst, d, len); s += len; d += len;
                if (s >= end) break;
                int back = src[s] | src[s + 1] << 8; s += 2;
                len = token & 15;
                if (len == 15) { int x; do { x = src[s++]; len += x; } while (x == 255); }
                for (len += 4; len > 0; len--, d++) dst[d] = dst[d - back];
            }
            return dst;
        }

        /// <summary>按解压后的位置读，用到哪块解哪块。</summary>
        byte[] Read(long at, int size)
        {
            var o = new byte[size];
            int lo = 0, hi = blocks.Count - 1;
            while (lo < hi) { var m = (lo + hi + 1) / 2; if (blocks[m].from <= at) lo = m; else hi = m - 1; }
            for (var n = 0; n < size; lo++)
            {
                var b = blocks[lo];
                if (!open.TryGetValue(lo, out var data)) open[lo] = data = Unpack(file, b.at, b.packed, b.size, b.kind);
                var skip = (int)(at + n - b.from); var k = Math.Min(size - n, b.size - skip);
                Buffer.BlockCopy(data, skip, o, n, k); n += k;
            }
            return o;
        }

        void Index(long start)
        {
            var head = Read(start, 48);
            if (Big(head, 8, 4) != 22) return;
            int meta = (int)Big(head, 20, 4); long dataAt = Big(head, 32, 8);
            var r = new BundleReader(Read(start + 48, meta));
            r.Text0(); r.Int(); var tree = r.Byte() != 0;
            var kinds = new int[r.Int()];
            for (var i = 0; i < kinds.Length; i++)
            {
                kinds[i] = r.Int(); r.Skip(3);
                r.Skip(kinds[i] == 114 ? 32 : 16);
                if (!tree) continue;
                int n = r.Int(), s = r.Int(); r.Skip(n * 32 + s); r.Skip(r.Int() * 4);
            }
            for (var n = r.Int(); n > 0; n--)
            {
                r.Align();
                var id = r.Long(); var at = r.Long(); var size = r.Int(); var kind = kinds[r.Int()];
                if (kind != 28 && kind != 213) continue;
                var where = start + dataAt + at;
                var o = new BundleReader(Read(where, Math.Min(size, 400)));
                var name = o.Text();
                if (kind == 28) { texAt[id] = (name, where, size); if (!textures.ContainsKey(name)) textures[name] = id; continue; }
                var q = new SpriteInfo { Rect = o.Floats(4) };
                o.Skip(8); o.Skip(16); o.Skip(4 + 8 + 4); o.Byte(); o.Align(); o.Skip(16 + 8);
                for (var k = o.Int(); k > 0; k--) o.Text();
                o.Skip(12 + 4); q.Texture = o.Long();
                if (!sprites.ContainsKey(name)) sprites[name] = q;
            }
        }

        public SpriteInfo Sprite(string name) => sprites.TryGetValue(name, out var s) ? s : null;
        /// <summary>Sprite 指向亮度图 X.Y，同名的 X 是完整彩图。</summary>
        public Pixels Color(long id) => !texAt.TryGetValue(id, out var t) ? null : !t.name.EndsWith(".Y") ? Decode(id) : textures.TryGetValue(t.name.Substring(0, t.name.Length - 2), out var full) ? Decode(full) : null;

        Pixels Decode(long id)
        {
            if (decoded.TryGetValue(id, out var done)) return done;
            var t = texAt[id]; var r = new BundleReader(Read(t.at, t.size));
            r.Text(); r.Int(); r.Skip(2); r.Align();
            int w = r.Int(), h = r.Int(); r.Skip(8); var format = r.Int(); r.Int(); r.Skip(3); r.Align();
            r.Text(); r.Byte(); r.Align(); r.Skip(4 * 3 + 24 + 8); r.Skip(r.Int()); r.Align();
            var data = r.Bytes(r.Int()); r.Align();
            long at = r.Long(); var size = r.Int(); var path = r.Text();
            if (size > 0) data = Read(nodes[path.Substring(path.LastIndexOf('/') + 1)].at + at, size);
            var bgra = ToBgra(data, w, h, format);
            return decoded[id] = bgra == null ? null : new Pixels { Width = w, Height = h, Bgra = Flip(bgra, w, h) };
        }

        static byte[] Flip(byte[] b, int w, int h)
        {
            var o = new byte[b.Length];
            for (var y = 0; y < h; y++) Buffer.BlockCopy(b, y * w * 4, o, (h - 1 - y) * w * 4, w * 4);
            return o;
        }

        static byte[] ToBgra(byte[] s, int w, int h, int format)
        {
            var o = new byte[w * h * 4];
            void Put(int i, int r, int g, int b, int a) { o[i] = (byte)b; o[i + 1] = (byte)g; o[i + 2] = (byte)r; o[i + 3] = (byte)a; }
            switch (format)
            {
                case 1: for (var i = 0; i < w * h; i++) Put(i * 4, 255, 255, 255, s[i]); return o;
                case 3: for (var i = 0; i < w * h; i++) Put(i * 4, s[i * 3], s[i * 3 + 1], s[i * 3 + 2], 255); return o;
                case 4: for (var i = 0; i < w * h * 4; i += 4) Put(i, s[i], s[i + 1], s[i + 2], s[i + 3]); return o;
                case 7: for (var i = 0; i < w * h; i++) { var c = s[i * 2] | s[i * 2 + 1] << 8; Put(i * 4, (c >> 11) * 255 / 31, (c >> 5 & 63) * 255 / 63, (c & 31) * 255 / 31, 255); } return o;
                case 10: case 12: break;
                default: return null;     // 25 = BC7，只有个别大图用，界面当作没有
            }
            var alpha = new int[8]; var rgb = new int[4, 3]; var p = 0;
            for (var by = 0; by < h; by += 4) for (var bx = 0; bx < w; bx += 4)
            {
                ulong bits = 0;
                if (format == 12)
                {
                    int a0 = alpha[0] = s[p], a1 = alpha[1] = s[p + 1];
                    for (var i = 1; i < 7; i++) alpha[i + 1] = a0 > a1 ? ((7 - i) * a0 + i * a1) / 7 : i < 5 ? ((5 - i) * a0 + i * a1) / 5 : i == 5 ? 0 : 255;
                    for (var i = 0; i < 6; i++) bits |= (ulong)s[p + 2 + i] << 8 * i;
                    p += 8;
                }
                int c0 = s[p] | s[p + 1] << 8, c1 = s[p + 2] | s[p + 3] << 8; var idx = BitConverter.ToUInt32(s, p + 4); p += 8;
                for (var i = 0; i < 2; i++) { var c = i == 0 ? c0 : c1; rgb[i, 0] = (c >> 11) * 255 / 31; rgb[i, 1] = (c >> 5 & 63) * 255 / 63; rgb[i, 2] = (c & 31) * 255 / 31; }
                var four = format == 12 || c0 > c1;
                for (var i = 0; i < 3; i++) { rgb[2, i] = four ? (2 * rgb[0, i] + rgb[1, i]) / 3 : (rgb[0, i] + rgb[1, i]) / 2; rgb[3, i] = four ? (rgb[0, i] + 2 * rgb[1, i]) / 3 : 0; }
                for (var i = 0; i < 16; i++)
                {
                    int x = bx + i % 4, y = by + i / 4, k = (int)(idx >> 2 * i & 3);
                    if (x < w && y < h) Put((y * w + x) * 4, rgb[k, 0], rgb[k, 1], rgb[k, 2], format == 12 ? alpha[(int)(bits >> 3 * i & 7)] : !four && k == 3 ? 0 : 255);
                }
            }
            return o;
        }

    }
}
