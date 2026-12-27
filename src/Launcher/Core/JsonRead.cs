using System.Collections.Generic;

namespace AliceGearAssistant.Launcher
{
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
