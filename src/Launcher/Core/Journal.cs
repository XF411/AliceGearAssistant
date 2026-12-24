using System;
using System.IO;

namespace AliceGearAssistant.Launcher
{
    public sealed class LogLine
    {
        public DateTime Time { get; set; }
        public string Level { get; set; }
        public string Text { get; set; }
        public string Clock => Time.ToString("HH:mm:ss");
        public override string ToString() => $"{Time:yyyy-MM-dd HH:mm:ss} {(Level == "error" ? "错误" : Level == "warn" ? "注意" : "　　")} {Text}";
    }

    /// <summary>日志：启动器自己的和插件的合在一起，写到 local/logs，一天一个文件。</summary>
    public sealed class Journal
    {
        static readonly DateTime started = DateTime.Now;
        readonly string suffix;

        /// <param name="suffix">界面和命令行同时开着时分开写。</param>
        public Journal(string suffix = "")
        {
            this.suffix = suffix;
            try { Files.Trim(Directory.CreateDirectory(Dir).FullName, 60); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
        }

        public static string Dir => Path.Combine(Settings.LocalDir, "logs");
        public event Action<LogLine> Added;

        public void Info(string text) => Add(DateTime.Now, "info", text);
        public void Warn(string text) => Add(DateTime.Now, "warn", text);
        public void Error(string text) => Add(DateTime.Now, "error", text);

        public void Add(DateTime time, string level, string text)
        {
            var line = new LogLine { Time = time, Level = level, Text = text };
            // 本程序启动前的只显示，不重复写进文件
            if (time >= started)
                try { File.AppendAllText(Path.Combine(Dir, $"{time:yyyy-MM-dd}{suffix}.log"), line + Environment.NewLine); }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
            Added?.Invoke(line);
        }
    }
}
