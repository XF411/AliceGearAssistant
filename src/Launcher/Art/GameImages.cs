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
}
