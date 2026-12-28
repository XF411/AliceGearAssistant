using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace AliceGearAssistant.Launcher.Tests
{
    /// <summary>
    /// 离线测试，只会启动假游戏（LaunchTarget 一开始就换掉），不碰真的游戏和 DMM。
    /// 可选参数：--work 目录（默认临时目录）　--shots 目录（把界面截图存到那里）　--only 名字
    /// </summary>
    static class Program
    {
        static readonly string bin = AppDomain.CurrentDomain.BaseDirectory;
        static string work, root;
        static int failed, passed;

        public static void Check(string name, bool ok, string saw = null)
        {
            if (ok) { passed++; return; }
            failed++;
            Console.WriteLine("不对：" + name + (saw == null ? "" : "　实际：" + saw));
        }

        static string Arg(string[] args, string name) { var i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }

        [STAThread]
        static int Main(string[] args)
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            work = Path.GetFullPath(Path.Combine(Arg(args, "--work") ?? Path.GetTempPath(), "aga-launcher-test"));
            root = Path.Combine(work, GameFolder.ProductId);
            Environment.SetEnvironmentVariable("AGA_LAUNCH_TARGET", Path.Combine(root, "alice_main.exe"));
            Settings.LocalDir = Path.Combine(work, "local");
            GameFolder.Bundled = Path.Combine(work, "bundled", "AliceGearAssistant.dll");
            // 测试一律不联网
            UpdateCheck.Fetch = _ => System.Threading.Tasks.Task.FromResult("[]");
            UpdateCheck.Browse = url => Check("不该打开网页", false, url);
            var only = Arg(args, "--only");
            if (only == "embedded") return EmbeddedTests.Run(Arg(args, "--partner"));
            if (only == "metadata")
            {
                var path = Arg(args, "--dll");
                try
                {
                    var asm = System.Reflection.Assembly.ReflectionOnlyLoad(File.ReadAllBytes(path));
                    Console.WriteLine(asm.FullName);
                    return asm.GetName().Name == Path.GetFileNameWithoutExtension(path) ? 0 : 1;
                }
                catch (Exception e) { Console.WriteLine(e.Message); return 1; }
            }
            if (only == "packages")
            {
                PackageTests.Run(Arg(args, "--previous"), Arg(args, "--current"), Arg(args, "--config"), Arg(args, "--expected-game"));
                Console.WriteLine($"升级包核对通过 {passed}，不对 {failed}");
                return failed == 0 ? 0 : 1;
            }
            // 纯逻辑回归，不打开应用、不查询或清理游戏进程。
            var logic = new[] { "plan", "schedule", "settings", "report", "update", "resident" };
            var tests = new Dictionary<string, Action>
            {
                ["plan"] = PlanTests, ["schedule"] = ScheduleTests, ["settings"] = SettingsTests, ["folder"] = FolderTests, ["install"] = () => InstallTests.Run(work), ["report"] = ReportTests,
                ["update"] = UpdateTests.Run, ["resident"] = ResidentTests.Run,
                ["offline-cli"] = () => CommandUpdateTests.Run(root, Fresh), ["exit-guard"] = ExitGuard,
                ["wire"] = () => ResidentTests.Wire(root, Fresh, StopFake), ["run"] = RunTests, ["trouble"] = TroubleTests, ["cli"] = CliTests, ["edge"] = () => WindowTests.Edge(Fresh, StopFake), ["pages"] = () => WindowTests.Pages(Arg(args, "--shots"), Arg(args, "--art"), Fresh, StopFake), ["window"] = () => WindowTests.Run(Arg(args, "--shots"), Arg(args, "--art"), Fresh, () => StopFake()),
            };
            try
            {
                foreach (var t in tests)
                {
                    // 一个进程里只能有一个 WPF 程序，edge 要单独跑；pages 已经包在 window 里
                    if (only == "logic" ? !logic.Contains(t.Key) : only == null ? t.Key == "edge" || t.Key == "pages" : t.Key != only) continue;
                    var clock = Stopwatch.StartNew();
                    try { t.Value(); }
                    catch (Exception e) { Check(t.Key + " 抛出异常", false, e.ToString()); }
                    Console.WriteLine($"{t.Key} {clock.Elapsed.TotalSeconds:0.0} 秒");
                }
            }
            finally { if (only != "logic" && !logic.Contains(only)) StopFake(); }
            Console.WriteLine($"通过 {passed}，不对 {failed}");
            return failed == 0 ? 0 : 1;
        }

        // ───── 场地 ─────

        /// <summary>重新摆一个假的游戏目录，不启动。</summary>
        static void Fresh(string scenario)
        {
            StopFake();
            if (Directory.Exists(work)) Retry(() => Directory.Delete(work, true));
            Directory.CreateDirectory(Path.Combine(root, "alice_main_Data"));
            foreach (var f in Directory.GetFiles(Path.Combine(bin, "fake"))) File.Copy(f, Path.Combine(root, Path.GetFileName(f)));
            var core = Directory.CreateDirectory(Path.Combine(root, "BepInEx", "core")).FullName;
            File.Copy(Path.Combine(bin, "fake", "BepInEx.dll"), Path.Combine(core, "BepInEx.dll"));
            // 缺代理时由真实安装流程补入匹配的 x64 版本，不把任意 PE 当作可用的引导。
            File.WriteAllText(Path.Combine(root, "doorstop_config.ini"), "[General]\nenabled = true\n");
            File.WriteAllText(Path.Combine(root, "scenario.txt"), scenario);
            Directory.CreateDirectory(Path.GetDirectoryName(GameFolder.Bundled));
            File.Copy(Path.Combine(bin, "plugin", "AliceGearAssistant.dll"), GameFolder.Bundled);
            new GameFolder(root).Install();
        }

        internal static byte[] Pe(ushort machine)
        {
            var b = new byte[0x200];
            BitConverter.GetBytes((ushort)0x5A4D).CopyTo(b, 0);
            b[0x3C] = 0x40;
            BitConverter.GetBytes(0x4550).CopyTo(b, 0x40);
            BitConverter.GetBytes(machine).CopyTo(b, 0x44);
            return b;
        }

        static void Retry(Action act)
        {
            for (var i = 0; ; i++)
                try { act(); return; }
                catch (Exception e) when (i < 30 && (e is IOException || e is UnauthorizedAccessException)) { System.Threading.Thread.Sleep(100); }
        }

        /// <summary>只结束测试目录里的假游戏。</summary>
        static void StopFake()
        {
            int pid;
            while ((pid = GameProcess.Find(root)) != 0)
                try { using (var p = Process.GetProcessById(pid)) { p.Kill(); p.WaitForExit(5000); } }
                catch (Exception e) when (e is ArgumentException || e is InvalidOperationException) { }
        }

        public static readonly DailyRunLimits Quick = new DailyRunLimits
        {
            Launch = TimeSpan.FromSeconds(3), LaunchHint = TimeSpan.FromSeconds(1), Plugin = TimeSpan.FromSeconds(3),
            Silent = TimeSpan.FromSeconds(7), Stall = TimeSpan.FromSeconds(2), Exit = TimeSpan.FromSeconds(4),
        };

        /// <summary>在当前线程上完整跑一轮，返回结果和日志。each 每次查看后调用。</summary>
        static (RunReport report, List<string> log) Play(string ids, bool exit = true, Action<Settings> setup = null, Action<GameLink, DailyRun> each = null, bool daily = false)
        {
            var settings = new Settings { GameDir = root };
            setup?.Invoke(settings);
            var journal = new Journal("-test");
            var lines = new List<string>();
            journal.Added += l => lines.Add(l.Level + " " + l.Text);
            var report = CommandLine.Wait(async () =>
            {
                var link = new GameLink(settings.Folder, journal) { IntervalMs = 100 };
                var run = new DailyRun(link, settings, journal, Quick);
                if (each != null) link.Updated += () => each(link, run);
                var done = false;
                var watching = link.Watch(() => done);
                var r = await run.Go(known => daily ? Plan.Daily(known, settings.IsOn) : ids.Split(',').ToList(), () => exit);
                done = true;
                await watching;
                return r;
            });
            return (report, lines);
        }

        static string Show(RunReport r) => string.Join(",", r.Results.Select(x => x.Task + ":" + x.Status));

        // ───── 不用开游戏的 ─────

        static void PlanTests()
        {
            foreach (var name in new[] { "免费招募", "免費招募" })
            {
                var old = new TaskInfo { Id = "free_gacha", Name = name, Desc = "原说明", DefaultOn = false };
                var display = Plan.ForDisplay(old);
                Check("选拔别名只更改显示 " + name, display.Name == "免费选拔" && display.Id == old.Id && !display.DefaultOn
                    && display.Desc == old.Desc && old.Name == name);
            }
            Check("保留私房状态和其他地区自定义名", Plan.ForDisplay(new TaskInfo { Id = "private_multi", Name = "招募中" }).Name == "招募中"
                && Plan.ForDisplay(new TaskInfo { Id = "free_gacha", Name = "每日免費偵察" }).Name == "每日免費偵察");
            TaskInfo T(string id, bool on = true) => new TaskInfo { Id = id, Name = id, DefaultOn = on };
            var all = new[] { "enter", "inbox", "mission_claim", "beginner_claim", "free_gacha", "gear_shop_free", "analyze", "auto_battle", "verify" }.Select(i => T(i)).Concat(new[] { T("brand_new"), T("story", false) }).ToList();
            string Join(IEnumerable<string> x) => string.Join(",", x);
            var full = Join(Plan.Daily(all, t => t.DefaultOn));
            Check("完整顺序", full == "enter,inbox,free_gacha,gear_shop_free,analyze,auto_battle,analyze,brand_new,beginner_claim,mission_claim,inbox,verify", full);
            Check("循环解析不再是日常里的任务", Plan.Fallback.All(t => t.Id != Plan.Retired));
            var multiPlan = Plan.Daily(Plan.Fallback, t => t.DefaultOn || t.Id == "private_multi");
            Check("联机之后才领任务，最后核对", multiPlan.IndexOf("private_multi") > 0 && multiPlan.IndexOf("mission_claim") > multiPlan.IndexOf("private_multi") && multiPlan.Last() == "verify");
            var one = Join(Plan.Daily(all, t => t.Id == "inbox"));
            Check("只勾一个就只跑一次", one == "inbox", one);
            var two = Join(Plan.Daily(all, t => t.Id == "inbox" || t.Id == "mission_claim"));
            Check("相邻的重复去掉", two == "inbox,mission_claim,inbox", two);
            var noBattle = Join(Plan.Daily(all, t => t.Id == "analyze"));
            Check("不打自动战斗时解析一次", noBattle == "analyze", noBattle);
            Check("插件没有的任务不会出现", !Plan.Daily(all.Take(2), _ => true).Contains("verify"));
            Check("什么都没勾", Plan.Daily(all, _ => false).Count == 0);
            Check("预发行版数字顺序和正式版", ReleaseVersion.Newer("0.1.0-beta.10", "0.1.0-beta.9")
                && !ReleaseVersion.Newer("0.1.0-beta.9", "0.1.0-beta.10") && ReleaseVersion.Newer("0.1.0", "0.1.0-beta.11")
                && !ReleaseVersion.Newer("0.1.0-beta.11", "0.1.0") && !ReleaseVersion.Newer("0.1.0+local", "0.1.0")
                && ReleaseVersion.Newer("1.0.0-alpha.1", "0.2.0"));
            var start = new DateTimeOffset(2026, 12, 26, 22, 59, 59, TimeSpan.FromHours(8));
            Check("恢复时日服跨日，只拦截尚有出击任务的计划", DailyRun.StaleBattlePlan(new[] { "enter", "auto_battle" }, start, start.AddSeconds(1))
                && !DailyRun.StaleBattlePlan(new[] { "verify" }, start, start.AddSeconds(1))
                && !DailyRun.StaleBattlePlan(new[] { "auto_battle" }, start, start.ToUniversalTime()));
            Check("等待时日服跨 15 点不沿用私房计划", DailyRun.StaleBattlePlan(new[] { "private_multi" }, start.AddHours(15), start.AddHours(15).AddSeconds(1)));
        }

        static void ScheduleTests()
        {
            Check("时间写法", Schedule.TryParse("7:05", out var a) && a == new TimeSpan(7, 5, 0) && Schedule.TryParse(" 23：59 ", out var b) && b == new TimeSpan(23, 59, 0));
            Check("错误的时间", !Schedule.TryParse("25:00", out _) && !Schedule.TryParse("7", out _) && !Schedule.TryParse(null, out _) && !Schedule.TryParse("07:60", out _));
            var at = new TimeSpan(7, 0, 0);
            DateTime D(int day, int h, int m, int s = 0) => new DateTime(2026, 12, day, h, m, s);
            Check("没到点", Schedule.Due(D(25, 6, 59, 58), D(25, 6, 59, 59), at) == null);
            Check("到点", Schedule.Due(D(25, 6, 59, 59), D(25, 7, 0, 0), at) == true);
            Check("过了不再触发", Schedule.Due(D(25, 7, 0, 0), D(25, 7, 0, 1), at) == null);
            Check("开程序时已经过点", Schedule.Due(D(25, 9, 0), D(25, 9, 0, 1), at) == null);
            Check("睡过头一会儿", Schedule.Due(D(25, 3, 0), D(25, 7, 20), at) == true);
            Check("睡过头太久", Schedule.Due(D(25, 3, 0), D(25, 12, 0), at) == false);
            Check("睡了两天，醒来刚好到点", Schedule.Due(D(23, 3, 0), D(25, 7, 1), at) == true);
            Check("时间没被改", !Schedule.ClockMoved(D(25, 7, 0), D(25, 7, 0, 1), TimeSpan.FromSeconds(1)));
            Check("睡眠不算改时间", !Schedule.ClockMoved(D(25, 3, 0), D(25, 7, 0), TimeSpan.FromHours(4)));
            Check("往后调了时间", Schedule.ClockMoved(D(25, 7, 0), D(25, 10, 0), TimeSpan.FromSeconds(1)));
            Check("往回调了时间", Schedule.ClockMoved(D(25, 7, 0), D(25, 4, 0), TimeSpan.FromSeconds(1)));
            Check("跨午夜", Schedule.Due(D(25, 23, 59, 59), D(26, 0, 0, 0), TimeSpan.Zero) == true);
            Check("下次", Schedule.Next(D(25, 6, 0), at) == D(25, 7, 0) && Schedule.Next(D(25, 7, 0), at) == D(26, 7, 0));
        }

        static void SettingsTests()
        {
            if (Directory.Exists(Settings.LocalDir)) Directory.Delete(Settings.LocalDir, true);
            var s = Settings.Load();
            Check("默认值", s.Minimize && s.Restart && !s.ExitGame && !s.ScheduleOn && s.IsOn(new TaskInfo { Id = "x" }) && !s.IsOn(new TaskInfo { Id = "x", DefaultOn = false }));
            s.GameDir = @"D:\游戏\a b";
            s.ExitGame = s.ScheduleOn = true;
            s.ScheduleTime = "06:30";
            s.Tasks["inbox"] = false;
            s.Options["story"] = new Dictionary<string, object> { ["until"] = 5.0 };
            s.SetOption("enter", "fullDownload", true);
            s.Known = new List<TaskInfo> { new TaskInfo { Id = "a", Name = "甲", Desc = "说明", DefaultOn = false } };
            s.Save();
            s.Save();
            var r = Settings.Load();
            Check("存取", r.GameDir == s.GameDir && r.ExitGame && r.ScheduleOn && r.ScheduleTime == "06:30" && !r.IsOn(new TaskInfo { Id = "inbox" }) && r.Option("enter", "fullDownload") is true && r.Option("enter", "x") == null
                && r.Options.Get("story").Number("until") == 5 && r.Known.Count == 1 && r.Known[0].Name == "甲" && !r.Known[0].DefaultOn);
            var old = new Settings { Known = new List<TaskInfo> { new TaskInfo { Id = "auto_battle", Name = "用掉每日戦術計画書" } } };
            old.SetOption("auto_battle", "stage", "1-1");
            old.SetOption("auto_battle", "switchParty", false);
            old.Save();
            var upgraded = Settings.Load();
            Check("beta.1 升级刷新旧列表，保留主线参数供插件拦截，不代开补关或联机",
                upgraded.Known.Any(t => t.Id == "auto_battle" && t.Name == "星期任务")
                && (string)upgraded.Option("auto_battle", "stage") == "1-1" && upgraded.Option("auto_battle", "switchParty") is false
                && upgraded.Option("auto_battle", "regularBattle") == null && !upgraded.IsOn(upgraded.Known.Single(t => t.Id == "private_multi")));
            foreach (var enabled in new[] { false, true })
            {
                var beta2 = new Settings();
                beta2.Tasks["private_multi"] = false;
                beta2.SetOption("auto_battle", "regularBattle", enabled);
                beta2.SetOption("auto_battle", "switchParty", false);
                beta2.SetOption("auto_battle", "evenIfFull", false);
                beta2.Save();
                var loaded = Settings.Load();
                Check("beta.2 补关、换队、容量和联机保持原值 " + enabled, Equals(loaded.Option("auto_battle", "regularBattle"), enabled)
                    && loaded.Option("auto_battle", "switchParty") is false && loaded.Option("auto_battle", "evenIfFull") is false
                    && !loaded.IsOn(loaded.Known.Single(t => t.Id == "private_multi")));
            }
            var beta4 = new Settings();
            Check("常驻开关和检查新版本的默认值", beta4.CheckUpdates && beta4.Resident["analyze"] is false && beta4.Resident["battle"] is false && beta4.Resident["mute"] is true);
            var file = Path.Combine(Settings.LocalDir, "settings.json");
            File.WriteAllText(file, "{\"tasks\":{\"analyze_loop\":true,\"inbox\":false},\"options\":{\"enter\":{\"muteMinimized\":false,\"fullDownload\":true}},\"known\":[{\"id\":\"inbox\",\"name\":\"收件箱\"},{\"id\":\"analyze_loop\",\"name\":\"循环解析\"}]}");
            beta4 = Settings.Load();
            Check("旧设置里勾过的循环解析、关掉的静音，搬成常驻开关", beta4.Resident["analyze"] is true && beta4.Resident["mute"] is false && beta4.Resident["battle"] is false && beta4.CheckUpdates);
            Check("旧的勾选和选项清掉，别的不动", !beta4.Tasks.ContainsKey(Plan.Retired) && beta4.Tasks["inbox"] is false && beta4.Option("enter", "muteMinimized") == null && beta4.Option("enter", "fullDownload") is true && beta4.Known.Single().Id == "inbox");
            beta4.Resident["analyze"] = false;
            beta4.Tasks[Plan.Retired] = true;
            beta4.CheckUpdates = false;
            beta4.ResidentSentTo = "12:34";
            beta4.Save();
            beta4 = Settings.Load();
            Check("只搬一次，之后以常驻开关为准", beta4.Resident["analyze"] is false && beta4.Resident["mute"] is false && !beta4.CheckUpdates && beta4.ResidentSentTo == "12:34");
            foreach (var never in new[] { "{\"tasks\":{\"analyze_loop\":false}}", "{\"tasks\":{}}", "{\"resident\":\"坏了\"}" })
            {
                File.WriteAllText(file, never);
                Check("没勾过就不打开 " + never, Settings.Load().Resident["analyze"] is false && Settings.Load().Resident["mute"] is true);
            }
            File.WriteAllText(file, "{\"tasks\":{\"analyze_loop\":true},\"options\":{\"enter\":{\"muteMinimized\":false}},\"resident\":{\"battle\":true}}");
            var mixed = Settings.Load();
            mixed.Save();
            mixed = Settings.Load();
            Check("新旧开关混存，逐项迁移缺的，不覆盖已有开关", mixed.Resident["analyze"] is true
                && mixed.Resident["mute"] is false && mixed.Resident["battle"] is true && !mixed.Tasks.ContainsKey("analyze_loop"));
            File.WriteAllText(file, "{坏了");
            Check("设置坏了用默认值并留备份", Settings.Load().ScheduleTime == "07:00" && File.Exists(file + ".bad"));
            var savedBad = File.ReadAllText(file + ".bad");
            string Denied()
            {
                try { Settings.Load(); return ""; }
                catch (UserError e) { return e.Message; }
            }
            Check("首次损坏另存原字节", savedBad == "{坏了");
            var keep = new Settings { CheckUpdates = false, Minimize = false, Restart = false };
            keep.Resident["battle"] = true;
            keep.Resident["mute"] = false;
            keep.Save();
            var original = File.ReadAllBytes(file);
            using (File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Check("独占时拒绝启动并说明如何重试", Denied().Contains("关掉占用它的程序"));
            var reopened = Settings.Load();
            Check("解除独占后开关和文件都没被改过", File.ReadAllBytes(file).SequenceEqual(original) && !reopened.CheckUpdates
                && !reopened.Restart && !reopened.Minimize && reopened.Resident["battle"] is true && reopened.Resident["mute"] is false);
            var backups = new HashSet<string> { file + ".bad" };
            foreach (var damaged in new[] { "", "{", "[]", "null", "{\"checkUpdates\":\"false\"}" })
            {
                File.WriteAllText(file, damaged);
                var bytes = File.ReadAllBytes(file);
                var recovered = Settings.Load();
                var path = Directory.GetFiles(Settings.LocalDir, "settings.json*.bad").SingleOrDefault(f => !backups.Contains(f));
                Check("损坏时另存原字节，不覆盖上次备份 " + damaged, path != null && backups.Add(path)
                    && File.ReadAllBytes(path).SequenceEqual(bytes) && File.ReadAllText(file + ".bad") == savedBad);
                Check("自动恢复默认值，提示实际文件名且不检查更新 " + damaged, !recovered.CheckUpdates
                    && recovered.ScheduleTime == "07:00" && !recovered.ScheduleOn && recovered.Resident["battle"] is false
                    && path != null && recovered.RecoveryNotice?.Contains(Path.GetFileName(path)) == true);
                Check("相同内容反复读取只用一份原件 " + damaged, Settings.Load().RecoveryNotice == recovered.RecoveryNotice
                    && Directory.GetFiles(Settings.LocalDir, "settings.json*.bad").Length == backups.Count);
                recovered.Save();
            }
            File.WriteAllText(file, "{");
            var repeat = Settings.Load();
            Check("更早的同内容副本仍可复用", backups.Any(f => File.ReadAllText(f) == "{" && repeat.RecoveryNotice.Contains(Path.GetFileName(f)))
                && Directory.GetFiles(Settings.LocalDir, "settings.json*.bad").Length == backups.Count);
            repeat.Save();
            var fixedSettings = Settings.Load();
            Check("修复后重开不会重复提示或擅自启用查询", fixedSettings.RecoveryNotice == null && !fixedSettings.CheckUpdates
                && backups.Count == 6 && backups.All(File.Exists));
            File.WriteAllBytes(file, original);
            Check("放回可用原件仍能沿用原设置", !Settings.Load().CheckUpdates);
        }

        static void FolderTests()
        {
            Fresh("normal");
            var f = new GameFolder(root);
            Check("都装好了", GameFolder.IsGame(root) && f.Ready, f.Conflict() + f.Loader() + f.Plugin());
            Check("版本号", f.InstalledVersion?.StartsWith("0.") == true, f.InstalledVersion);

            var cnf = Path.Combine(work, "dmmgame.cnf");
            string Entry(string id, string dir) => "{\"productId\":\"" + id + "\",\"detail\":{\"installed\":true,\"path\":" + Json.Write(dir) + "}}";
            File.WriteAllText(cnf, "{\"defaultInstallDir\":\"x\",\"contents\":[" + Entry("other", @"C:\other") + "," + Entry(GameFolder.ProductId, root) + "]}");
            Check("从 DMM 配置找到", GameFolder.Detect(cnf) == root);
            File.WriteAllText(cnf, "{\"contents\":[" + Entry(GameFolder.ProductId, @"C:\nowhere") + "]}");
            Check("配置里的目录已经没了", GameFolder.Detect(cnf) == null);
            File.WriteAllText(cnf, "{\"contents\":[");
            Check("配置坏了", GameFolder.Detect(cnf) == null && GameFolder.Detect(cnf + "x") == null);

            File.WriteAllText(Path.Combine(f.PluginDir, "AliceGearAssistant.dll"), "旧的");
            Check("插件不一样", f.Plugin() == PluginState.Outdated);
            f.Install();
            Check("更新插件", f.Plugin() == PluginState.Ready);
            var other = Directory.CreateDirectory(Path.Combine(root, "BepInEx", "plugins", "别的插件")).FullName;
            f.Remove();
            Check("只移除自己的", f.Plugin() == PluginState.Missing && !Directory.Exists(f.PluginDir) && Directory.Exists(other));

            // 游戏里的插件比本程序新：点“开始”和定时都不能悄悄换回旧的，也不开游戏
            f.Install();
            var newer = Path.Combine(f.PluginDir, "AliceGearAssistant.dll");
            File.Copy(Path.Combine(bin, "fake", "0Harmony.dll"), newer, true);
            var version = f.InstalledVersion;
            var (run, _) = Play("inbox");
            Check("误开旧启动器不会换回旧插件", f.Plugin() == PluginState.Newer && f.InstalledVersion == version && run.Problem.Contains("更新的启动器") && GameProcess.Find(root) == 0, run.Problem);
            f.Install();
            Check("手动点安装可以换，但要说明", f.Plugin() == PluginState.Ready && f.InstallNotice.Contains("比本程序新"), f.InstallNotice);
        }

        static void ReportTests()
        {
            RunReport R(string statuses, string problem = "") => new RunReport { Problem = problem, Results = statuses.Split(',').Where(s => s.Length > 0).Select(s => new TaskResult { Task = "t", Status = s }).ToList() };
            int Code(string statuses, string problem = "") { var r = R(statuses, problem); r.Judge(); return r.ExitCode; }
            Check("退出码", Code("done,nothing,locked") == 0 && Code("done,failed") == 1 && Code("failed,blocked") == 2 && Code("maintenance,skipped") == 3 && Code("done,skipped") == 1 && Code("done", "出事了") == 1);
            Check("总结", R("done,nothing").Summary == "全部完成" && R("done,failed,blocked").Summary == "完成 1 项，1 项要你处理，1 项失败" && R("").Summary == "没有完成" && R("done,locked").Summary == "完成 1 项，1 项还没解锁", R("done,failed,blocked").Summary);
        }

        // ───── 用假游戏跑 ─────

        // 全部使用隔离目录的无窗口进程。检查是否真的向该进程发出过 /quit。
        static void ExitGuard()
        {
            int Calls()
            {
                var path = Path.Combine(root, "quit.log");
                return File.Exists(path) ? File.ReadAllLines(path).Length : 0;
            }
            void Expect(string label, RunReport r, int code, int calls)
            {
                var seen = Calls();
                var running = GameProcess.Find(root) != 0;
                Console.WriteLine($"{label}，结果 {r.ExitCode}，退出请求 {seen}，进程还在 {running}");
                Check(label, r.ExitCode == code && seen == calls && running == (calls == 0), r.Problem + " " + Show(r));
            }
            Action<Settings> noWindow = s => s.Minimize = false;
            Fresh("wire-battle");
            var denied = Play("enter,inbox", setup:noWindow);
            Expect("战斗中进主页被阻不退出", denied.report, RunReport.NeedsHuman, 0);
            Check("进入失败的原因和保持打开可见", denied.log.Any(l => l.Contains("日常未跑完，游戏保持打开")) && denied.report.Results[0].Detail.Contains("正在战斗"));
            Fresh("wire-room");
            Expect("房间里进主页被阻不退出", Play("enter,inbox", setup:noWindow).report, RunReport.NeedsHuman, 0);
            Fresh("wire-notentered");
            Expect("进主页失败不退出", Play("enter", setup:noWindow).report, RunReport.Failed, 0);
            Fresh("wire-restartbattle");
            var retry = Play("enter,analyze,verify", setup:s => { s.Minimize = false; s.Restart = true; });
            Check("重启时保护玩家战斗且不重试", retry.report.Restarts == 0 && retry.report.ExitCode == RunReport.NeedsHuman
                && retry.report.Problem.Contains("正在战斗中，没有关闭游戏") && GameProcess.Find(root) != 0 && Calls() == 1
                && retry.log.All(l => !l.Contains("没能关掉游戏")), retry.report.Problem + "，请求 " + Calls());
            Fresh("wire-latebattle");
            var lateBattle = Play("enter,inbox", setup:noWindow);
            Check("正常退出前又进入战斗，插件拒绝且不重试", lateBattle.report.ExitCode == RunReport.Ok && Calls() == 1 && GameProcess.Find(root) != 0
                && lateBattle.log.Any(l => l.Contains("正在战斗中，没有关闭游戏")) && lateBattle.log.All(l => !l.Contains("没能关掉游戏")));
            Fresh("wire-failed");
            Expect("正常跑到底含单项失败仍按设置退出", Play("enter,analyze,verify", setup:noWindow).report, RunReport.Failed, 1);
            Fresh("wire-restart");
            var restarted = Play("enter,analyze,verify", setup:s => { s.Minimize = false; s.Restart = true; }).report;
            Expect("未在战斗中正常重启并跑完退出", restarted, RunReport.Ok, 2);
            Check("只重启一次", restarted.Restarts == 1);
            Fresh("wire-blocked");
            Expect("进主页遇到条款不退出", Play("enter,inbox", setup:noWindow).report, RunReport.NeedsHuman, 0);
            foreach (var cause in new[] { "account", "clock", "disk" })
            {
                Fresh("wire-" + cause);
                var failure = Play("inbox,analyze", setup:noWindow).report;
                Expect("最后一项全局报错也不退出 " + cause, failure, RunReport.NeedsHuman, 0);
                Check("没有跳过项也认得中断 " + cause, Show(failure) == "inbox:done,analyze:blocked");
            }
            Fresh("wire-normal");
            var pending = Play("", setup:noWindow, daily:true).report;
            Expect("核对每日任务还有未领，正常跑完仍退出", pending, RunReport.NeedsHuman, 1);
            Check("保留待办项和原因", pending.Results.Last().Status == "blocked" && pending.Results.Last().Detail.Contains("还差"));
            Fresh("wire-capacity");
            Expect("收件箱达到上限仍退出", Play("inbox", setup:noWindow).report, RunReport.NeedsHuman, 1);
            Fresh("wire-stars");
            Expect("已过关缺星仍退出", Play("auto_battle", setup:noWindow).report, RunReport.NeedsHuman, 1);
            Fresh("wire-maintenance");
            Expect("活动维护不影响正常结束", Play("auto_battle", setup:noWindow).report, RunReport.Maintenance, 1);
            Fresh("wire-terminal");
            var terminal = Play("enter,analyze", setup:noWindow).report;
            Expect("战斗中只能回标题时重启一次并跑完退出", terminal, RunReport.Ok, 2);
            Check("终局错误重启后只跑剩余任务", terminal.Restarts == 1 && Show(terminal) == "enter:done,analyze:done");
            Fresh("wire-retryable");
            var recoverable = Play("enter,analyze", setup:noWindow).report;
            Check("还可以重试的战斗不得退出", recoverable.Restarts == 0 && Calls() == 1 && GameProcess.Find(root) != 0
                && recoverable.ExitCode == RunReport.NeedsHuman && recoverable.Problem.Contains("正在战斗中"));
            Fresh("wire-otherround");
            var mismatch = Play("inbox", setup:noWindow).report;
            Expect("收到别轮的结果不退出", mismatch, RunReport.NeedsHuman, 0);
            Check("错轮不计为成功，也不按错误进度重启", mismatch.Count("skipped") == 1 && mismatch.Restarts == 0 && mismatch.Problem.Contains("不一致"));
            Fresh("wire-oldstatus");
            Expect("旧状态缺少整轮标志不推断已跑完", Play("inbox", setup:noWindow).report, RunReport.Ok, 0);
            Fresh("wire-normal");
            Expect("任务没有获准启动不退出", Play("no_such_task", setup:noWindow).report, RunReport.BadArguments, 0);
            Fresh("wire-slow");
            var stopped = Play("inbox,verify", setup:noWindow, each:(l, run) => { if (l.Now.Status?.Task == "inbox") run.Stop(); }).report;
            Expect("任务中途点停止不退出", stopped, RunReport.Failed, 0);
            Check("停止回执保留", stopped.Stopped);
            Fresh("wire-normal");
            var late = Play("inbox", setup:noWindow, each:(l, run) =>
            {
                if (l.Now.Status?.Idle == true && l.Now.Status.Results.Count > 0) run.Stop();
            }).report;
            Expect("最后一项已完成时点停止也不退出", late, RunReport.Ok, 0);
            Check("任务完成后仍记得收到停止", late.Stopped);
            Fresh("wire-normal");
            Expect("关掉跑完关闭游戏后不退出", Play("enter,inbox", false, noWindow).report, RunReport.Ok, 0);
            Fresh("wire-normal");
            Expect("正常结束按开关退出", Play("enter,inbox,free_gacha,auto_battle", setup:noWindow).report, RunReport.Ok, 1);
            CompletionTests.Run(root, Fresh);
        }

        static void RunTests()
        {
            Fresh("normal");
            var minimized = false;
            var (r, log) = Play("", daily: true, each: (l, _) => minimized |= l.Now.Minimized);
            Check("完整一轮仍有未领", r.ExitCode == RunReport.NeedsHuman && r.Results.Count == 10 && r.Problem == "" && r.Restarts == 0, r.ExitCode + " " + Show(r) + r.Problem);
            Check("新任务排在收尾之前", Show(r).Contains("analyze:done,extra:done,mission_claim:done,inbox:done,verify:blocked"), Show(r));
            Check("默认不勾的没跑", !Show(r).Contains("story"));
            Check("窗口最小化过", minimized);
            Check("跑完关掉游戏", GameProcess.Find(root) == 0 && log.Any(l => l.Contains("游戏已关闭")));
            Check("插件日志收到了", log.Any(l => l.Contains("[收件箱] 第 1 步")) && log.Count(l => l.Contains("已启动，版本")) == 1);
            Check("带上余额和每日任务", r.Gem.Number("after") == 1500 && r.DailyMissions is List<object> m && m.Count == 1);
            r.Save();
            var saved = RunReport.Last();
            Check("结果能存能读", saved != null && Show(saved) == Show(r) && saved.NameOf("inbox") == "收件箱" && saved.Summary == r.Summary);

            Fresh("normal");
            File.WriteAllText(Path.Combine(root, "BepInEx", "plugins", "AliceGearAssistant", "AliceGearAssistant.dll"), "旧的");
            (r, log) = Play("inbox", exit: false);
            Check("启动前自动更新插件", r.ExitCode == 0 && new GameFolder(root).Plugin() == PluginState.Ready && log.Any(l => l.Contains("插件已更新")), r.Problem);
            var pid = GameProcess.Find(root);
            Check("没要求就不关游戏", pid != 0);
            string refused = null;
            try { new GameFolder(root).Install(); }
            catch (UserError e) { refused = e.Message; }
            Check("游戏开着时不动插件文件", refused?.Contains("游戏还开着") == true, refused);
            (r, log) = Play("inbox,verify", exit: false);
            Check("游戏已经开着就直接用", r.ExitCode == RunReport.NeedsHuman && GameProcess.Find(root) == pid && Show(r) == "inbox:done,verify:blocked", Show(r) + r.Problem);
            (r, _) = Play("nope", exit: false);
            Check("任务名不对", r.ExitCode == RunReport.BadArguments && r.Problem.Contains("nope"), r.ExitCode + r.Problem);

            Fresh("blocked");
            (r, _) = Play("enter,inbox,verify");
            Check("要人处理的原因写清楚", r.ExitCode == 2 && Show(r) == "enter:blocked,inbox:skipped,verify:skipped" && r.Results[0].Detail.Contains("条款") && r.Restarts == 0, Show(r));
        }

        static void TroubleTests()
        {
            Fresh("crash");
            var (r, log) = Play("inbox,analyze,verify");
            Check("闪退后重启接着跑", r.ExitCode == 0 && r.Restarts == 1 && Show(r) == "inbox:done,analyze:done,verify:done", r.ExitCode + Show(r) + r.Problem);

            Fresh("crashloop");
            (r, _) = Play("inbox,analyze,verify");
            Check("一直闪退就不再试", r.ExitCode == 1 && r.Restarts == 2 && Show(r) == "inbox:done,analyze:failed,verify:skipped" && r.Results[1].Detail.Contains("游戏中途退出了") && r.Results[1].Detail.Contains("第 3 步"), r.ExitCode + Show(r) + r.Results[1].Detail);

            Fresh("crash");
            (r, _) = Play("inbox,analyze,verify", setup: s => s.Restart = false);
            Check("不重启时照实写", r.ExitCode == 1 && r.Restarts == 0 && Show(r) == "inbox:done,analyze:failed,verify:skipped", r.ExitCode + Show(r));

            Fresh("restart");
            (r, _) = Play("inbox,analyze,verify");
            Check("断线后重启接着跑", r.ExitCode == 0 && r.Restarts == 1 && Show(r) == "inbox:done,analyze:done,verify:done", r.ExitCode + Show(r) + r.Problem);

            Fresh("dialog");
            string dialog = null;
            (r, log) = Play("inbox,analyze,verify", each: (l, _) =>
            {
                if (l.Now.Dialog == null || dialog != null) return;
                dialog = l.Now.Dialog;
                File.WriteAllText(Path.Combine(root, "dismiss"), "");
            });
            Check("认出系统消息框，点掉后接着跑", r.ExitCode == 0 && dialog == "エラー：接続に失敗しました。", dialog + Show(r));

            Fresh("dialog");
            (r, log) = Play("inbox,analyze,verify", exit: false);
            Check("消息框一直没人点", r.ExitCode == 2 && r.Problem.Contains("エラー") && Show(r) == "inbox:done,analyze:failed,verify:skipped" && log.Any(l => l.StartsWith("warn") && l.Contains("系统消息框")), r.ExitCode + r.Problem + Show(r));

            Fresh("noplugin");
            (r, _) = Play("inbox");
            Check("插件没加载", r.ExitCode == 4 && r.Problem.Contains("插件没有加载") && Show(r) == "inbox:skipped", r.ExitCode + r.Problem);

            Fresh("normal");
            var target = Environment.GetEnvironmentVariable("AGA_LAUNCH_TARGET");
            Environment.SetEnvironmentVariable("AGA_LAUNCH_TARGET", Path.Combine(work, "没有这个.exe"));
            (r, _) = Play("inbox");
            Check("启动不了", r.ExitCode == 4 && r.Problem.Contains("没能启动 DMM"), r.Problem);
            Environment.SetEnvironmentVariable("AGA_LAUNCH_TARGET", Path.Combine(Environment.SystemDirectory, "rundll32.exe"));
            (r, log) = Play("inbox");
            Check("DMM 一直没把游戏开起来", r.ExitCode == 4 && r.Problem.Contains("DMM 窗口") && log.Any(l => l.Contains("可能在更新")), r.Problem);
            Environment.SetEnvironmentVariable("AGA_LAUNCH_TARGET", target);

            Fresh("slow");
            (r, _) = Play("inbox,verify", exit: false, each: (l, run) => { if (l.Now.Status?.Task == "inbox") run.Stop(); });
            Check("中途停止", r.Stopped && r.ExitCode == 1 && Show(r) == "inbox:skipped,verify:skipped" && r.Summary == "已停止", Show(r) + r.Summary);

            (r, _) = Play("inbox", exit: false, each: (l, run) =>
            {
                // 抢在它前面先开一轮
                if (l.Now.Status?.Idle == true && run.Phase == "等插件就绪" || l.Now.Status?.Idle == true && run.Phase == "检查") l.Now.Client.Run(new[] { "verify" }, null).Wait();
            });
            Check("已经有一轮在跑", r.ExitCode == RunReport.Busy, r.ExitCode + r.Problem);

            StopFake();
            new GameFolder(root).Remove();
            (r, _) = Play("inbox");
            Check("没装插件就不启动游戏", r.ExitCode == 4 && r.Problem.Contains("没有安装") && GameProcess.Find(root) == 0, r.Problem);

            Fresh("quitstuck");
            (r, log) = Play("inbox");
            Check("关不掉游戏也照实说", r.ExitCode == 0 && log.Any(l => l.Contains("没能关掉游戏")) && GameProcess.Find(root) != 0);
        }

        static void CliTests()
        {
            Fresh("normal");
            // 把程序复制到单独的目录，连同 local/ 一起测
            var app = Directory.CreateDirectory(Path.Combine(work, "app")).FullName;
            File.Copy(Path.Combine(bin, "AliceGearAssistant.exe"), Path.Combine(app, "AliceGearAssistant.exe"));
            Directory.CreateDirectory(Path.Combine(app, "local"));      // 有这个文件夹，设置和日志就放在程序旁边

            (int code, string output, string error) Cli(string args)
            {
                var start = new ProcessStartInfo(Path.Combine(app, "AliceGearAssistant.exe"), args) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, StandardErrorEncoding = System.Text.Encoding.UTF8 };
                using (var p = Process.Start(start))
                {
                    var error = p.StandardError.ReadToEndAsync();
                    var output = p.StandardOutput.ReadToEnd();
                    p.WaitForExit();
                    return (p.ExitCode, output, error.Result);
                }
            }

            var (code, o, e) = Cli("--check --game \"" + root + "\"");
            Check("--check", code == 0 && Json.Parse(o).Text("plugin") == "ready" && Json.Parse(o).Text("gameDir") == root, code + o + e);
            new GameFolder(root).Remove();
            (code, o, e) = Cli("--check --game \"" + root + "\"");
            Check("--check 没装插件", code == 4 && Json.Parse(o).Text("plugin") == "missing", code + o);
            (code, o, e) = Cli("--install --game \"" + root + "\"");
            Check("--install", code == 0 && new GameFolder(root).Plugin() == PluginState.Ready, code + o + e);
            (code, o, e) = Cli("--uninstall --game \"" + root + "\"");
            Check("--uninstall", code == 0 && new GameFolder(root).Plugin() == PluginState.Missing, code + o + e);
            Cli("--install --game \"" + root + "\"");
            (code, o, e) = Cli("--run analyze_loop,inbox,free_gacha --exit --game \"" + root + "\"");
            var json = Json.Parse(o);
            Check("--run", code == 0 && json.Flag("ok") && json.Items("results").Count == 2 && json.Items("results")[0].Text("detail") == "领取 12 件，剩 0 件" && GameProcess.Find(root) == 0, code + o + e);
            Check("输出只有 ASCII，一行 JSON", o.All(c => c < 128) && o.Trim().Split('\n').Length == 1);
            Check("过程写到标准错误", e.Contains("[收件箱]"), e);
            Check("循环解析不再当任务跑，说明去哪开", e.Contains("“常驻”页"), e);
            Check("常驻开关告诉这次启动的游戏一次", File.ReadAllLines(Path.Combine(root, "resident.log")).Length == 1);
            Check("存下结果和日志", Directory.GetFiles(Path.Combine(app, "local", "runs")).Length == 1 && Directory.GetFiles(Path.Combine(app, "local", "logs"), "*-cli.log").Length == 1);
            (code, o, e) = Cli("--bogus");
            Check("参数不对", code == 64 && e.Contains("--bogus"), code + e);
            (code, o, e) = Cli("--help");
            Check("--help", code == 0 && o.Contains("--run"));
        }
    }
}
