using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace AliceGearAssistant.Launcher
{
    public static class Files
    {
        /// <summary>先写临时文件再替换，中途断电也不会留下半截。</summary>
        public static void Write(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path + ".tmp", text, new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(path + ".tmp", path, null); else File.Move(path + ".tmp", path);
        }

        /// <summary>只留最新的 keep 个。文件名以日期开头，按名字排就是按时间排。</summary>
        public static void Trim(string dir, int keep)
        {
            foreach (var old in new DirectoryInfo(dir).GetFiles().OrderByDescending(f => f.Name, StringComparer.Ordinal).Skip(keep)) old.Delete();
        }
    }
}
