using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AliceGearAssistant.Launcher
{
    /// <summary>界面用到的官方图。XAML 里写 {Binding [名字], Source={x:Static a:Art.Now}}；还没读到或者没有时是 null。</summary>
    public sealed class Art : Bindable
    {
        public static Art Now { get; } = new Art();

        /// <summary>界面里的名字 → 游戏里的名字、只要上面多少行。</summary>
        static readonly Dictionary<string, (string sprite, int keep)> names = new Dictionary<string, (string, int)>
        {
            ["enter"] = ("homePage02UIAtlasIconHome", 999), ["inbox"] = ("homePage02UIAtlas02IconMailBox", 999), ["mission_claim"] = ("homePage02UIAtlasIconOffer", 999),
            ["beginner_claim"] = ("homePageUIAtlasIconBeginnerMission", 999), ["free_gacha"] = ("homePageUIAtlasIconGacha", 104), ["gear_shop_free"] = ("homePageUIAtlasIconAnotherGearShop", 999),
            ["analyze"] = ("homePageUIAtlasIconAnalyze", 104), ["auto_battle"] = ("homePageUIAtlasIconStandingQuest", 104), ["verify"] = ("homePageUIAtlasIconBonusLog", 999), ["story"] = ("homePageUIAtlasIconScenario", 999),
            ["private_multi"] = ("homePageUIAtlasIconMulti", 104), ["nav_resident"] = ("homePageUIAtlasIconAnalyze", 104),
            ["nav_daily"] = ("homePageUIAtlasIconStandingQuest", 104), ["nav_option"] = ("homePage02UIAtlas02IconOption", 999), ["nav_log"] = ("homePage02UIAtlas02IconNews", 999),
            ["logo"] = ("AegisHeaderLogoL", 999), ["map"] = ("commonPageUIAtlas02ComWinMap", 999), ["ring"] = ("GachaUIAtlasCommonLoginWindowBaseDeco", 999),
            ["check_on"] = ("questUIAtlasMissionCheckOnAlpha", 999), ["check_off"] = ("questUIAtlasMissionCheckNone", 999),
            ["link0"] = ("commonPageUIAtlasTransmissionStatus0", 999), ["link1"] = ("commonPageUIAtlasTransmissionStatus1", 999), ["link2"] = ("commonPageUIAtlasTransmissionStatus2", 999), ["link3"] = ("commonPageUIAtlasTransmissionStatus3", 999),
        };

        /// <summary>登录奖励用的 Q 版角色，一共 11 个。</summary>
        public const int Characters = 11;

        /// <summary>白底、靠叠底混合的图，要换算成普通透明图。</summary>
        static readonly HashSet<string> multiply = new HashSet<string> { "check_off", "ring" };

        Dictionary<string, ImageSource> images = new Dictionary<string, ImageSource>();
        string loaded, shown;

        public ImageSource this[string name] => name != null && images.TryGetValue(name, out var i) ? i : null;
        public bool Any => images.Count > 0;

        /// <summary>
        /// 在后台读，读完一起换上。窗口每次回到前面都会调用；资源文件没变就不重读。
        /// 游戏还没下载完资源、正在更新时会读不全，等文件变了再读一次。
        /// </summary>
        public async Task Load(string gameDir)
        {
            if (gameDir == null) return;
            var now = gameDir + string.Concat(GameImages.Files(gameDir, GameImages.CacheDir).Select(f => "|" + (f.Exists ? f.Length + "," + f.LastWriteTimeUtc.Ticks : "")));
            if (now == loaded) return;
            loaded = now;
            var found = await Task.Run(() => Read(gameDir));
            // 正在更新时可能读不出来，已经有的图先留着
            if (now != loaded || found.Count < images.Count && images.Count > 0 && now.StartsWith(shown + "|")) return;
            shown = gameDir;
            images = found;
            Changed("Item[]");
            Changed(nameof(Any));
        }

        static BitmapSource Gray(BitmapSource s)
        {
            var b = new byte[s.PixelWidth * s.PixelHeight * 4];
            s.CopyPixels(b, s.PixelWidth * 4, 0);
            for (var i = 0; i < b.Length; i += 4)
            {
                b[i] = b[i + 1] = b[i + 2] = (byte)((b[i] * 29 + b[i + 1] * 150 + b[i + 2] * 77) / 256);
                b[i + 3] = (byte)(b[i + 3] * 55 / 100);
            }
            var gray = BitmapSource.Create(s.PixelWidth, s.PixelHeight, 96, 96, PixelFormats.Bgra32, null, b, s.PixelWidth * 4);
            gray.Freeze();
            return gray;
        }

        static Dictionary<string, ImageSource> Read(string gameDir)
        {
            var found = new Dictionary<string, ImageSource>();
            var game = new GameImages(gameDir, GameImages.CacheDir);
            foreach (var n in names.Concat(Enumerable.Range(1, Characters).Select(i => new KeyValuePair<string, (string, int)>("chr" + i, ($"LoginBonusUIAtlasLoginCheck{i}day", 999)))))
                // 一张读不出来不影响别的
                try { if (game.Sprite(n.Value.Item1, n.Value.Item2, multiply.Contains(n.Key)) is ImageSource image) found[n.Key] = image; }
                catch (Exception e) when (!(e is OutOfMemoryException)) { }
            foreach (var task in Plan.Fallback)
                if (found.TryGetValue(task.Id, out var icon)) found["gray_" + task.Id] = Gray((BitmapSource)icon);
            return found;
        }
    }
}
