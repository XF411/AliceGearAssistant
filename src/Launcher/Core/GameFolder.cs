using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Principal;

namespace AliceGearAssistant.Launcher
{
    public enum PluginState { Missing, Outdated, Ready }

    /// <summary>操作没做成，内容可以直接给人看。</summary>
    public sealed class UserError : Exception
    {
        public UserError(string message) : base(message) { }
    }

    /// <summary>游戏目录：找到它，看插件和 BepInEx 装没装好。</summary>
    public sealed class GameFolder
    {
        public const string ProductId = "alicegearaegisexe";
        const string PluginFile = "AliceGearAssistant.dll";

        public readonly string Root;

        public GameFolder(string root) => Root = root;

        public string PluginDir => Path.Combine(Root, "BepInEx", "plugins", "AliceGearAssistant");
        public string RuntimeDir => Path.Combine(PluginDir, "runtime");
        public string LoaderLog => Path.Combine(Root, "BepInEx", "LogOutput.log");
        string Installed => Path.Combine(PluginDir, PluginFile);

        /// <summary>测试时换成别的插件文件；平时是 null，用嵌在程序里的。</summary>
        public static string Bundled { get; set; }
        static byte[] embedded;

        /// <summary>随程序带的插件。</summary>
        public static byte[] BundledPlugin
        {
            get
            {
                if (Bundled != null) return File.ReadAllBytes(Bundled);
                if (embedded != null) return embedded;
                using (var from = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("plugin.dll"))
                using (var to = new MemoryStream()) { from.CopyTo(to); return embedded = to.ToArray(); }
            }
        }
        /// <summary>插件和本程序一起编译，版本相同。</summary>
        public static string BundledVersion => Bundled != null ? VersionOf(Bundled) : Installer.Version;

        public static bool IsGame(string dir) =>
            !string.IsNullOrWhiteSpace(dir) && File.Exists(Path.Combine(dir, "alice_main.exe")) && Directory.Exists(Path.Combine(dir, "alice_main_Data"));

        /// <summary>从 DMM 客户端的配置里找。找不到返回 null。</summary>
        public static string Detect(string config = null)
        {
            config = config ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "dmmgameplayer5", "dmmgame.cnf");
            try
            {
                var game = Json.Parse(File.ReadAllText(config)).Items("contents").FirstOrDefault(c => c.Text("productId") == ProductId);
                var path = game.Get("detail").Text("path");
                return IsGame(path) ? path : null;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is FormatException) { return null; }
        }

        /// <summary>装不了的原因，比如有别的 mod 工具占着；缺什么、坏什么不算，安装时会补上。</summary>
        public string Conflict() { new Installer(Root).Loader(out var problem); return problem; }

        public LoaderState Loader() => new Installer(Root).Loader(out _);

        public PluginState Plugin()
        {
            if (!File.Exists(Installed)) return PluginState.Missing;
            return File.ReadAllBytes(Installed).SequenceEqual(BundledPlugin) ? PluginState.Ready : PluginState.Outdated;
        }

        /// <summary>插件和 BepInEx 都在，能直接开游戏。</summary>
        public bool Ready => Loader() == LoaderState.Good && Plugin() == PluginState.Ready;

        public static string VersionOf(string file) => File.Exists(file) ? FileVersionInfo.GetVersionInfo(file).ProductVersion?.Split('+')[0] : null;
        public string InstalledVersion => VersionOf(Installed);

        /// <summary>没有写入权限时怎么办：以管理员身份重开本程序去做，做成返回 null，没做成返回原因。由窗口设置，命令行和测试里是 null。</summary>
        public static Func<string, string, string> Elevate { get; set; }

        static bool IsAdmin
        {
            get { using (var me = WindowsIdentity.GetCurrent()) return new WindowsPrincipal(me).IsInRole(WindowsBuiltInRole.Administrator); }
        }

        /// <summary>安装、更新或修复插件和 BepInEx。以管理员身份装的，普通权限的游戏可能写不进去，要放开几处。</summary>
        public void Install(bool share = false) => WithRights("install", () => new Installer(Root).Install(share || IsAdmin));

        /// <summary>卸掉插件；BepInEx 是本程序装的、又没有别的插件在用时一起卸。返回说明。</summary>
        public string Remove()
        {
            var said = "插件已卸载";
            WithRights("uninstall", () => said = new Installer(Root).Uninstall());
            return said;
        }

        void WithRights(string action, Action act)
        {
            try { act(); }
            catch (NeedAdmin)
            {
                if (Elevate == null) throw new UserError("没有写入权限，写不进 " + Root + "。请用管理员身份运行，或者看看是不是被杀毒软件拦住了");
                var why = Elevate(action, Root);
                if (why != null) throw new UserError(why);
            }
        }
    }

    /// <summary>读 JSON 用的小工具，缺了就给空值，不抛异常。</summary>
    public static class JsonRead
    {
        public static object Get(this object o, string key) => o is Dictionary<string, object> map && map.TryGetValue(key, out var v) ? v : null;
        public static string Text(this object o, string key) => o.Get(key) as string ?? "";
        public static bool Flag(this object o, string key, bool missing = false) => o.Get(key) as bool? ?? missing;
        public static double Number(this object o, string key) => o.Get(key) as double? ?? 0;
        public static List<object> Items(this object o, string key) => o.Get(key) as List<object> ?? new List<object>();
    }
}
