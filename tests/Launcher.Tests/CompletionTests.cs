using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace AliceGearAssistant.Launcher.Tests
{
    /// <summary>用无窗口夹具走界面的同一套模型，确认收尾使用当时的设置。</summary>
    static class CompletionTests
    {
        public static void Run(string root, Action<string> fresh)
        {
            foreach (var start in new[] { false, true })
            {
                fresh("wire-slow");
                var settings = new Settings { GameDir = root, ExitGame = start, Minimize = false };
                foreach (var t in settings.Known) settings.Tasks[t.Id] = t.Id == "inbox";
                settings.Tasks["extra"] = false;
                settings.Save();
                CommandLine.Wait(async () =>
                {
                    var model = new MainModel(Program.Quick);
                    var watching = model.Watch();
                    try
                    {
                        var run = model.Start();
                        while (!run.IsCompleted && !model.Steps.Any(s => s.Status == "running" && s.Name == "受取箱"))
                            await Task.Delay(50);
                        Program.Check("在任务进行时改开关 " + start, !run.IsCompleted);
                        model.ExitGame = !start;
                        await run;
                        var file = Path.Combine(root, "quit.log");
                        var requests = File.Exists(file) ? File.ReadAllLines(file).Length : 0;
                        Program.Check("收尾读最后一次设置 " + start, requests == (start ? 0 : 1) && (GameProcess.Find(root) != 0) == start
                            && Settings.Load().ExitGame == !start && RunReport.Last()?.ExitCode == RunReport.Ok, "请求 " + requests);
                    }
                    finally { model.Close(); await watching; }
                    return 0;
                });
            }

            foreach (var state in new[] { "none", "done", "blocked", "missing" })
            {
                fresh("wire");
                Directory.CreateDirectory(Settings.LocalDir);
                if (state == "done" || state == "blocked")
                {
                    var last = new RunReport();
                    last.Results.Add(new TaskResult { Task = "verify", Status = state });
                    last.Judge();
                    last.Save();
                }
                var folder = state == "missing" ? Path.Combine(root, "不存在") : root;
                var path = Path.Combine(Settings.LocalDir, "settings.json");
                File.WriteAllText(path, "{\"gameDir\":" + Json.Write(folder) + ",\"checkUpdates\":\"x\"}");
                var original = File.ReadAllBytes(path);
                CommandLine.Wait(async () =>
                {
                    var model = new MainModel(Program.Quick);
                    var watching = model.Watch();
                    try
                    {
                        model.ExitGame = true;
                        await Task.Delay(1250);
                        Program.Check("重新保存后仍提示原件位置 " + state, model.SayText.Contains("settings.json.bad")
                            && (state == "missing" ? model.NoticeButton == "选择…" && model.SayText.Contains("alice_main.exe") : model.SayTitle == "设置有问题")
                            && File.ReadAllBytes(path + ".bad").SequenceEqual(original) && !Settings.Load().CheckUpdates, model.SayTitle + model.SayText);
                    }
                    finally { model.Close(); await watching; }
                    return 0;
                });
            }
        }
    }
}
