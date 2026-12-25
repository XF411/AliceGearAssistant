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
    /// <summary>
    /// 从本机装好的游戏里读界面图片。只读，不联网，不写缓存；官方图片不进仓库也不进发布包。
    /// 游戏换了 Unity 大版本、加密方式或图片名字时会读不到，返回 null，由界面退回自己画的样子。
    /// </summary>
    public sealed class GameImages
    {
        readonly List<UnityBundle> bundles = new List<UnityBundle>();
        public readonly List<string> Problems = new List<string>();

        /// <summary>游戏下载资源的地方。</summary>
        public static string CacheDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @"AppData\LocalLow\COLOPL, Inc_\アリス・ギア・アイギス");

        public GameImages(string gameDir, string cacheDir)
        {
            var main = Path.Combine(gameDir, "alice_main_Data", "data.unity3d");
            Add("安装目录", () => new UnityBundle(ReadShared(main)));
            foreach (var name in downloads) Add(name, () => new UnityBundle(Unmask(ReadShared(FileOf(name, cacheDir)), ReadShared(main, 64))));
        }

        static readonly string[] downloads = { "globalAssets", "pageAssets" };
        static string FileOf(string name, string cacheDir) => Path.Combine(cacheDir, BitConverter.ToString(MD5.Create().ComputeHash(Encoding.Unicode.GetBytes(name))).Replace("-", "").ToLowerInvariant() + ".unity3d");

        /// <summary>要读的几个文件，用来看它们变没变。</summary>
        public static IEnumerable<FileInfo> Files(string gameDir, string cacheDir) => new[] { Path.Combine(gameDir, "alice_main_Data", "data.unity3d") }.Concat(downloads.Select(n => FileOf(n, cacheDir))).Select(f => new FileInfo(f));

        /// <summary>先找下载缓存，最后找安装目录：后者图少而且旧，但没下载过数据也有。</summary>
        IEnumerable<int> Order() => Enumerable.Range(1, bundles.Count).Select(i => i % bundles.Count);

        void Add(string name, Func<UnityBundle> open)
        {
            try { bundles.Add(open()); }
            // 文件格式变了什么异常都可能出，一律当作没有图
            catch (Exception e) when (!(e is OutOfMemoryException)) { Problems.Add(name + "：" + e.Message); }
        }

        /// <summary>按名字取一张图，四周透明的部分裁掉。找不到返回 null。</summary>
        public BitmapSource Sprite(string name, int keep = int.MaxValue, bool multiply = false)
        {
            foreach (var i in Order())
                if (bundles[i].Sprite(name) is SpriteInfo s && bundles[i].Color(s.Texture) is Pixels p)
                {
                    int x = (int)Math.Round(s.Rect[0]), y = (int)Math.Round(s.Rect[1]), w = (int)Math.Round(s.Rect[2]), h = (int)Math.Round(s.Rect[3]);
                    return p.Crop(x, p.Height - y - h, w, h, keep, multiply);
                }
            return null;
        }

        static byte[] ReadShared(string path, int max = int.MaxValue)
        {
            using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                var b = new byte[(int)Math.Min(f.Length, max)];
                for (int n = 0, k; n < b.Length && (k = f.Read(b, n, b.Length - n)) > 0;) n += k;
                return b;
            }
        }

        /// <summary>缓存里的包多 32 字节校验头，开头 128 字节做过 16 字节循环异或。
        /// 安装目录的 data.unity3d 是明文，两者文件头相同，对照一下就得到异或用的字节，不用把密钥写进程序。</summary>
        static byte[] Unmask(byte[] raw, byte[] plain)
        {
            var skip = Encoding.ASCII.GetString(raw, 0, 5) == "CRC32" ? 32 : 0;
            var b = new byte[raw.Length - skip];
            Buffer.BlockCopy(raw, skip, b, 0, b.Length);
            if (b[8] == 0 && b[9] == 0 && b[10] == 0) return b;
            var mask = new byte[16];
            var end = UnityBundle.HeaderEnd(plain);
            for (var p = end - 1; p >= 8; p--) mask[(p + b.Length) & 15] = (byte)(b[p] ^ plain[p]);
            for (var p = 8; p < 136 && p < b.Length; p++) b[p] ^= mask[(p + b.Length) & 15];
            return b;
        }
    }

    sealed class SpriteInfo { public float[] Rect; public long Texture; }

    sealed class Pixels
    {
        public int Width, Height; public byte[] Bgra;
        /// <summary>
        /// 只看上面 keep 行（底栏图标下面带倒影，不要），再裁掉四周的透明。
        /// multiply：游戏里靠叠底混合的白底图，换算成普通透明图，透明度 = 1 − 最暗的通道。
        /// </summary>
        public BitmapSource Crop(int x, int y, int w, int h, int keep, bool multiply)
        {
            h = Math.Min(h, keep);
            var all = new byte[w * h * 4];
            for (var r = 0; r < h; r++) Buffer.BlockCopy(Bgra, ((y + r) * Width + x) * 4, all, r * w * 4, w * 4);
            if (multiply)
                for (var i = 0; i < all.Length; i += 4)
                {
                    var a = 255 - Math.Min(all[i], Math.Min(all[i + 1], all[i + 2]));
                    for (var c = 0; c < 3; c++) all[i + c] = (byte)(a == 0 ? 0 : (all[i + c] - 255 + a) * 255 / a);
                    all[i + 3] = (byte)a;
                }
            int left = w, top = h, right = -1, bottom = -1;
            for (var r = 0; r < h; r++)
                for (var c = 0; c < w; c++)
                    if (all[(r * w + c) * 4 + 3] > 8) { left = Math.Min(left, c); right = Math.Max(right, c); top = Math.Min(top, r); bottom = r; }
            if (right < 0) return null;
            int cw = right - left + 1, ch = bottom - top + 1;
            var o = new byte[cw * ch * 4];
            for (var r = 0; r < ch; r++) Buffer.BlockCopy(all, ((top + r) * w + left) * 4, o, r * cw * 4, cw * 4);
            var s = BitmapSource.Create(cw, ch, 96, 96, PixelFormats.Bgra32, null, o, cw * 4);
            s.Freeze();
            return s;
        }
    }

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
            var r = new Reader(Read(start + 48, meta));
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
                var o = new Reader(Read(where, Math.Min(size, 400)));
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
            var t = texAt[id]; var r = new Reader(Read(t.at, t.size));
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

        sealed class Reader
        {
            readonly byte[] b; int p;
            public Reader(byte[] data) { b = data; }
            public byte Byte() => b[p++];
            public int Int() { p += 4; return BitConverter.ToInt32(b, p - 4); }
            public long Long() { p += 8; return BitConverter.ToInt64(b, p - 8); }
            public float[] Floats(int n) { var f = new float[n]; for (var i = 0; i < n; i++, p += 4) f[i] = BitConverter.ToSingle(b, p); return f; }
            public byte[] Bytes(int n) { var o = new byte[n]; Buffer.BlockCopy(b, p, o, 0, n); p += n; return o; }
            public void Skip(int n) => p += n;
            public void Align() => p = p + 3 & ~3;
            public string Text() { var n = Int(); p += n; var s = Encoding.UTF8.GetString(b, p - n, n); Align(); return s; }
            public void Text0() => p = Array.IndexOf(b, (byte)0, p) + 1;
        }
    }
}
