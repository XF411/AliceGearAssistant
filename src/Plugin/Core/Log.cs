using System;
using System.Collections.Generic;
using System.Linq;

namespace AliceGearAssistant
{
    /// <summary>日志：留最近 2000 行给启动器取，同时交给 BepInEx 写文件。</summary>
    public static class Log
    {
        const int Keep = 2000;

        sealed class Line { public long N; public string Time, Level, Text; }

        static readonly Queue<Line> lines = new Queue<Line>();
        static long last;

        /// <summary>参数：级别、内容。</summary>
        public static Action<string, string> Sink;

        public static void Info(string text) => Add("info", text);
        public static void Warn(string text) => Add("warn", text);
        public static void Error(string text) => Add("error", text);

        static void Add(string level, string text)
        {
            lock (lines)
            {
                lines.Enqueue(new Line { N = ++last, Time = Clock.Iso(DateTimeOffset.Now), Level = level, Text = text });
                if (lines.Count > Keep) lines.Dequeue();
            }
            Sink?.Invoke(level, text);
        }

        /// <summary>取编号大于 after 的行。</summary>
        public static Dictionary<string, object> Read(long after)
        {
            lock (lines)
            {
                return new Dictionary<string, object>
                {
                    ["next"] = last,
                    ["lines"] = lines.Where(l => l.N > after).Select(l => new Dictionary<string, object>
                    {
                        ["n"] = l.N, ["time"] = l.Time, ["level"] = l.Level, ["text"] = l.Text,
                    }).ToList(),
                };
            }
        }
    }
}
