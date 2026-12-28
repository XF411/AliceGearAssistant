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
}
