using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace AliceGearAssistant
{
    [BepInPlugin(Id, "AliceGearAssistant", Version)]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string Id = "aga.assistant", Version = "0.1.0";

        /// <summary>每个任务都要用的接口。</summary>
        static readonly ApiGroup[] always = { GameState.Api, Windows.Api, Guide.Api, Home.Api, Pregame.Api, Ui.Protection };

        readonly MainThread main = new MainThread();
        readonly PlayerInput player = new PlayerInput();
        readonly MinimizedSound sound = new MinimizedSound();
        AnalyzeLoop analyze;
        BattleAssist assist;
        HintBox hint;
        // 汉化插件会按名字读 runner.Busy 和 resident.Busy，改名要两边一起改
        Runner runner;
        Resident resident;
        HttpServer server;
        string runtime;
        List<object> selfCheck;
        QuitGate quit;

        void Awake()
        {
            gameObject.hideFlags = HideFlags.HideAndDontSave;
            DontDestroyOnLoad(gameObject);
            Log.Sink = (level, text) => Logger.Log(level == "error" ? LogLevel.Error : level == "warn" ? LogLevel.Warning : LogLevel.Info, text);
            runtime = Path.Combine(Path.GetDirectoryName(Info.Location), "runtime");
            Directory.CreateDirectory(Path.Combine(runtime, "results"));

            var harmony = new Harmony(Id);
            InputPatch.Apply(harmony);
            StayInBackground.Wanted = () => runner != null && runner.Busy;
            var foreground = StayInBackground.Apply(harmony);
            selfCheck = CheckGame(foreground);

            runner = new Runner(AllTasks())
            {
                GoHome = Home.Go,
                Unavailable = Missing,
                Trouble = Pregame.ErrorDialog,
                ReadGem = () => GameState.Api.Ok ? GameState.Gem : null,
                Cleanup = VirtualPointer.Off,
                Finished = Save,
            };
            resident = StartResident();
            quit = new QuitGate(() => runner.Busy, () => GameState.Api.Ok,
                () => GameState.Battle != null, () => GameState.PageName,
                () => runner.Round?.Interrupted == true && runner.Round.Results.Exists(r => r.Restart) && Pregame.Dead);
            var api = new Api(runner)
            {
                Resident = resident,
                Where = () => GameState.Api.Ok ? (GameState.PageName, GameState.Scene, GameState.LoggedIn) : ("", GameState.Scene, false),
                SelfCheck = () => selfCheck,
                Quit = () => quit.Request(Clock.Now),
            };
            server = new HttpServer(r => main.Run(() => api.Handle(r)));
            server.Start();
            var build = FileVersionInfo.GetVersionInfo(Info.Location).ProductVersion?.Split('+')[0] ?? Version;
            Write("session.json", Api.Map("port", server.Port, "token", server.Token, "pid", Process.GetCurrentProcess().Id, "version", build, "gameVersion", Application.version));
            Log.Info($"已启动，版本 {build}，游戏版本 {Application.version}");
        }

        void Update()
        {
            Clock.Advance(Time.unscaledDeltaTime);
            main.Pump();
            player.Tick();
            sound.Tick();
            // 常驻功能排在日常前面：日常一开始，它们在同一帧就让开
            analyze.Tick(Clock.Now, runner.Busy, player.Playing, player.Pressed);
            assist.Tick(Clock.Now, runner.Busy, player.Toggled, player.Clicked);
            hint.Show(assist.Hint(Clock.Now));
            runner.Tick(Clock.Now);
            if (quit.Tick(Clock.Now)) { Log.Info("退出游戏"); Application.Quit(); }
        }

        /// <summary>
        /// 日常和常驻共用一个虚拟指针，所以同时只有一个在动手：日常优先；循环解析只在主页，战斗辅助只在战斗里，两者碰不到一起。
        /// </summary>
        Resident StartResident()
        {
            var noAnalyze = Missing(new AnalyzeTask());
            var noAssist = Missing(new StoryTask());
            long? Gem() => GameState.Gem;
            analyze = new AnalyzeLoop
            {
                Unavailable = () => noAnalyze,
                LoggedIn = () => GameState.LoggedIn,
                Look = AnalyzeTask.Stock,
                NotNow = AnalyzeTask.NotNow,
                Work = AnalyzeTask.Again,
                Trouble = Pregame.ErrorDialog,
                ReadGem = Gem,
                Cleanup = VirtualPointer.Off,
            };
            assist = new BattleAssist
            {
                Unavailable = () => noAssist,
                Battle = () => GameState.Battle,
                Supported = () => BattleAssist.Allowed(Combat.QuestKind, Combat.Online, Combat.Commander),
                CanAct = () => Combat.CanAct,
                Held = () => Combat.Held,
                FailedWindow = () => Combat.Failed != null,
                Turns = turn => Combat.Turn(turn, single: true),
                Trouble = Pregame.ErrorDialog,
                ReadGem = Gem,
                Cleanup = VirtualPointer.Off,
                Scans = () => Ui.Scans,
            };
            hint = gameObject.AddComponent<HintBox>();
            sound.Turn(ReadMute());
            sound.Changed = SaveMute;
            return new Resident(analyze, assist, sound);
        }

        void SaveMute()
        {
            try { Write("resident.json", Api.Map("mute", sound.On)); }
            catch (Exception e) { Log.Warn("静音设置没存下来，这次照样有效：" + e.Message); }
        }

        /// <summary>静音开关由插件自己记着，不开启动器也有效。没记过、读不出来都算开。</summary>
        bool ReadMute()
        {
            try
            {
                var path = Path.Combine(runtime, "resident.json");
                return !File.Exists(path) || !(Json.Parse(File.ReadAllText(path)) is Dictionary<string, object> map && map.TryGetValue("mute", out var on) && on is false);
            }
            catch (Exception e) { Log.Warn("读不出上次的静音设置，按打开处理：" + e.Message); return true; }
        }

        void OnApplicationQuit()
        {
            sound.Restore();
            server?.Stop();
            try { File.Delete(Path.Combine(runtime, "session.json")); }
            catch (IOException) { }
        }

        public static List<DailyTask> AllTasks() => typeof(DailyTask).Assembly.GetTypes()
            .Where(t => t.IsSubclassOf(typeof(DailyTask)) && !t.IsAbstract)
            .Select(t => (DailyTask)Activator.CreateInstance(t)).ToList();

        static string Missing(DailyTask task)
        {
            if (InputPatch.Problem != null) return "模拟点击没有装好：" + InputPatch.Problem;
            var bad = always.Concat(task.Needs).Where(g => !g.Ok).Distinct().ToList();
            return bad.Count == 0 ? null : "游戏更新后有东西对不上，要等本程序更新：" + string.Join("；", bad.Select(g => g.Name + "缺 " + g.Missing));
        }

        static List<object> CheckGame(string foreground)
        {
            var rows = new List<object>
            {
                Row("模拟点击", InputPatch.Problem == null, InputPatch.Problem == null ? InputPatch.Detail : InputPatch.Problem + "，所有任务已停用"),
                Row("不抢前台", foreground == null, foreground == null ? "" : foreground + "，关公告时游戏窗口可能会跳到前面"),
            };
            foreach (var g in ApiGroup.All()) rows.Add(Row(g.Name, g.Ok, g.Ok ? "" : "缺 " + g.Missing + "，用到它的功能已停用"));
            return rows;

            object Row(string name, bool ok, string detail)
            {
                if (ok) Log.Info($"自检 {name}：正常 {detail}"); else Log.Error($"自检 {name}：{detail}");
                return Api.Map("name", name, "ok", ok, "detail", detail);
            }
        }

        /// <summary>每轮一个文件：runtime/results/日期-序号.json。</summary>
        void Save(Round round)
        {
            try
            {
                var day = round.StartedAt.ToString("yyyyMMdd");
                var n = 1;
                while (File.Exists(Path.Combine(runtime, "results", $"{day}-{n:00}.json"))) n++;
                Write(Path.Combine("results", $"{day}-{n:00}.json"), round.ToJson());
            }
            catch (Exception e) { Log.Error("结果文件没写成：" + e.Message); }
        }

        /// <summary>先写临时文件再改名，别的程序不会读到半截。</summary>
        void Write(string name, object data)
        {
            var path = Path.Combine(runtime, name);
            File.WriteAllText(path + ".tmp", Json.Write(data), new UTF8Encoding(false));
            if (File.Exists(path)) File.Delete(path);
            File.Move(path + ".tmp", path);
        }
    }
}
