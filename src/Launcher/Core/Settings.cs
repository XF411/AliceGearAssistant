using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace AliceGearAssistant.Launcher
{
    /// <summary>设置，存在 settings.json。程序旁边有 local 文件夹就放那里，没有就放 %LOCALAPPDATA%\AliceGearAssistant。</summary>
    public sealed class Settings
    {
        public static string LocalDir { get; set; } = FindLocal();

        static string FindLocal()
        {
            var beside = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "local");
            return Directory.Exists(beside) ? beside : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AliceGearAssistant");
        }
        static string FilePath => Path.Combine(LocalDir, "settings.json");

        /// <summary>空表示自动找。</summary>
        public string GameDir = "";
        public bool Minimize = true, Restart = true, ExitGame, ScheduleOn, CheckUpdates = true;
        public string ScheduleTime = "07:00";
        /// <summary>看板角色，1～11。</summary>
        public int Navigator = 9;
        /// <summary>只记手动改过的勾选，其余按插件的默认值。</summary>
        public Dictionary<string, object> Tasks = new Dictionary<string, object>();
        /// <summary>原样传给插件的任务选项，例如 {"enter":{"fullDownload":true}}。</summary>
        public Dictionary<string, object> Options = new Dictionary<string, object>();
        /// <summary>“常驻”页的三个开关，名字和接口里的一样。</summary>
        public Dictionary<string, object> Resident = new Dictionary<string, object> { ["analyze"] = false, ["battle"] = false, ["mute"] = true };
        /// <summary>常驻开关已经告诉过哪个游戏进程。重开本程序后认得出是同一个，不会盖掉玩家在游戏里改的。</summary>
        public string ResidentSentTo = "";
        /// <summary>上次连上插件时拿到的任务列表。</summary>
        public List<TaskInfo> Known = Plan.Fallback;

        public bool IsOn(TaskInfo t) => Tasks.TryGetValue(t.Id, out var on) && on is bool b ? b : t.DefaultOn;

        /// <summary>任务选项，名字和默认值见 docs/design.md。没改过就是 null，由插件用自己的默认值。</summary>
        public object Option(string task, string name) => Options.Get(task).Get(name);

        public void SetOption(string task, string name, object value)
        {
            if (!(Options.Get(task) is Dictionary<string, object> map)) Options[task] = map = new Dictionary<string, object>();
            map[name] = value;
        }

        public GameFolder Folder()
        {
            var dir = GameDir.Length > 0 ? GameDir : GameFolder.Detect();
            return GameFolder.IsGame(dir) ? new GameFolder(Path.GetFullPath(dir)) : null;
        }

        /// <summary>本次恢复时提示实际保存的原件名，不写进下次设置。</summary>
        public string RecoveryNotice { get; private set; }

        public static Settings Load() => Read(true);

        /// <summary>只查安装状态时不写文件。</summary>
        internal static Settings Inspect() => Read(false);

        static Settings Read(bool preserve)
        {
            try { return Parse(preserve); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                throw new UserError("读不到设置，原来的设置还在，请关掉占用它的程序再打开。\n" + FilePath);
            }
        }

        static string Preserve(byte[] source)
        {
            // 仅当内容也相同时才复用已有副本。保留每份不同的原件，包括空文件。
            foreach (var path in Directory.EnumerateFiles(LocalDir, "settings.json*.bad"))
            {
                try
                {
                    var file = new FileInfo(path);
                    if ((file.Attributes & FileAttributes.ReparsePoint) == 0 && file.Length == source.Length
                        && File.ReadAllBytes(path).SequenceEqual(source)) return file.Name;
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
            }
            var copy = FilePath + ".bad";
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            for (var i = 1; File.Exists(copy); i++) copy = FilePath + "." + stamp + "-" + i + ".bad";
            using (var stream = new FileStream(copy, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                stream.Write(source, 0, source.Length);
            return Path.GetFileName(copy);
        }

        static Settings Parse(bool preserve)
        {
            var s = new Settings();
            object o = null;
            byte[] source;
            try { source = File.ReadAllBytes(FilePath); }
            catch (FileNotFoundException) { return s; }
            catch (DirectoryNotFoundException) { return s; }
            try
            {
                using (var reader = new StreamReader(new MemoryStream(source), new UTF8Encoding(false, true)))
                    o = Json.Parse(reader.ReadToEnd());
            }
            catch (Exception e) when (e is FormatException || e is DecoderFallbackException) { }
            if (!(o is Dictionary<string, object> map) || map.TryGetValue("checkUpdates", out var check) && !(check is bool))
            {
                // 无法确认原来的联网选择时保持关闭。能读的其余设置继续用。
                s.RecoveryNotice = preserve
                    ? "设置文件内容有误，已恢复默认，原来的存成了 " + Preserve(source)
                    : "设置文件内容有误，只检查安装状态，原文件未改动。";
                s.CheckUpdates = false;
                if (!(o is Dictionary<string, object>)) return s;
            }
            s.GameDir = o.Text("gameDir");
            s.Minimize = o.Flag("minimize", true);
            s.Restart = o.Flag("restart", true);
            s.ExitGame = o.Flag("exitGame");
            s.ScheduleOn = o.Flag("scheduleOn");
            if (Schedule.TryParse(o.Text("scheduleTime"), out _)) s.ScheduleTime = o.Text("scheduleTime");
            if (o.Number("navigator") is double n && n >= 1 && n <= Art.Characters) s.Navigator = (int)n;
            s.CheckUpdates = o.Flag("checkUpdates", s.CheckUpdates);
            s.Tasks = o.Get("tasks") as Dictionary<string, object> ?? s.Tasks;
            s.Options = o.Get("options") as Dictionary<string, object> ?? s.Options;
            // 循环解析和最小化静音以前是日常的任务和选项。没存过常驻开关的才搬，所以只搬一次
            var enter = s.Options.Get("enter") as Dictionary<string, object>;
            var resident = o.Get("resident");
            s.Resident["analyze"] = resident.Flag("analyze", s.Tasks.Flag(Plan.Retired, false));
            s.Resident["mute"] = resident.Flag("mute", enter.Flag("muteMinimized", true));
            s.Resident["battle"] = resident.Flag("battle", false);
            s.ResidentSentTo = o.Text("residentSentTo");
            s.Tasks.Remove(Plan.Retired);
            enter?.Remove("muteMinimized");
            var known = o.Items("known").ConvertAll(TaskInfo.From).Where(t => t.Id != Plan.Retired).ToList();
            if (known.Count > 0 && !known.Any(t => t.Id == "auto_battle" && t.Name == "用掉每日戦術計画書")) s.Known = known;
            return s;
        }

        public void Save() => Files.Write(FilePath, Json.Write(new Dictionary<string, object>
        {
            ["gameDir"] = GameDir, ["minimize"] = Minimize, ["restart"] = Restart, ["exitGame"] = ExitGame, ["scheduleOn"] = ScheduleOn, ["scheduleTime"] = ScheduleTime, ["navigator"] = (double)Navigator,
            ["checkUpdates"] = CheckUpdates, ["resident"] = Resident, ["residentSentTo"] = ResidentSentTo,
            ["tasks"] = Tasks, ["options"] = Options, ["known"] = Known.ConvertAll(t => t.ToJson()),
        }));
    }
}
