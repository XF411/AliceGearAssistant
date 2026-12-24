using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace AliceGearAssistant.Launcher
{
    public enum PluginState { Missing, Outdated, Ready }

    /// <summary>操作没做成，内容可以直接给人看。</summary>
    public sealed class UserError : Exception
    {
        public UserError(string message) : base(message) { }
    }

    /// <summary>游戏目录：找到它，检查 BepInEx，装本项目自己的插件文件。别的文件一律不碰。</summary>
    public sealed class GameFolder
    {
        public const string ProductId = "alicegearaegisexe", LoaderUrl = "https://github.com/BepInEx/BepInEx/releases";
        const string PluginFile = "AliceGearAssistant.dll";

        public readonly string Root;

        public GameFolder(string root) => Root = root;

        public string PluginDir => Path.Combine(Root, "BepInEx", "plugins", "AliceGearAssistant");
        public string RuntimeDir => Path.Combine(PluginDir, "runtime");
        public string LoaderLog => Path.Combine(Root, "BepInEx", "LogOutput.log");
        string Installed => Path.Combine(PluginDir, PluginFile);

        /// <summary>随程序带的插件。</summary>
        public static string Bundled { get; set; } = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "plugin", PluginFile);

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

        /// <summary>BepInEx 有什么问题；没问题返回 null。</summary>
        public string LoaderProblem()
        {
            var core = Path.Combine(Root, "BepInEx", "core");
            var proxy = Path.Combine(Root, "winhttp.dll");
            var config = Path.Combine(Root, "doorstop_config.ini");
            if (File.Exists(Path.Combine(core, "BepInEx.Core.dll"))) return "装的是 BepInEx 6，本程序需要 BepInEx 5（文件名带 win_x64_5.4）";
            if (!File.Exists(Path.Combine(core, "BepInEx.dll")) || !File.Exists(proxy) || !File.Exists(config))
                return "游戏目录里没有 BepInEx 5。请下载文件名带 win_x64_5.4 的压缩包，解压到游戏目录";
            if (!Is64Bit(proxy)) return "装的是 32 位的 BepInEx，游戏是 64 位的，请换成文件名带 win_x64_5.4 的";
            if (Regex.IsMatch(File.ReadAllText(config), @"^\s*enabled\s*=\s*false", RegexOptions.Multiline | RegexOptions.IgnoreCase))
                return "BepInEx 被关掉了：doorstop_config.ini 里的 enabled 要改成 true";
            return null;
        }

        static bool Is64Bit(string dll)
        {
            using (var r = new BinaryReader(File.Open(dll, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)))
            {
                if (r.BaseStream.Length < 0x40) return false;
                r.BaseStream.Position = 0x3C;
                var header = r.ReadInt32();
                if (header < 0 || header + 6 > r.BaseStream.Length) return false;
                r.BaseStream.Position = header + 4;
                return r.ReadUInt16() == 0x8664;
            }
        }

        public PluginState Plugin()
        {
            if (!File.Exists(Installed)) return PluginState.Missing;
            return !File.Exists(Bundled) || File.ReadAllBytes(Installed).SequenceEqual(File.ReadAllBytes(Bundled)) ? PluginState.Ready : PluginState.Outdated;
        }

        public static string VersionOf(string file) => File.Exists(file) ? FileVersionInfo.GetVersionInfo(file).ProductVersion?.Split('+')[0] : null;
        public string InstalledVersion => VersionOf(Installed);

        /// <summary>安装或更新插件，只写自己的那一个文件。</summary>
        public void InstallPlugin()
        {
            var problem = LoaderProblem();
            if (problem != null) throw new UserError(problem);
            if (!File.Exists(Bundled)) throw new UserError("程序目录里缺 plugin\\" + PluginFile + "，请重新下载完整的压缩包");
            Change("安装插件", () =>
            {
                Directory.CreateDirectory(PluginDir);
                File.Copy(Bundled, Installed, true);
            });
        }

        /// <summary>移除插件，只删自己的目录。</summary>
        public void RemovePlugin() => Change("移除插件", () => { if (Directory.Exists(PluginDir)) Directory.Delete(PluginDir, true); });

        void Change(string what, Action act)
        {
            if (GameProcess.Find(Root) != 0) throw new UserError("游戏正在运行，先关掉游戏再" + what);
            try { act(); }
            catch (UnauthorizedAccessException) { throw new UserError(what + "失败：没有写入权限。请右键本程序，用管理员身份运行一次"); }
            catch (IOException e) { throw new UserError(what + "失败：" + e.Message); }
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
