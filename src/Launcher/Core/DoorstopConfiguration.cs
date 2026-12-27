using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace AliceGearAssistant.Launcher
{
    /// <summary>只认 Doorstop 的有效节。自定义节可以使用同名键，禁止全文件替换。</summary>
    sealed class DoorstopConfiguration
    {
        const RegexOptions Options = RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        readonly string text;
        readonly Encoding encoding;
        readonly Group enabled;
        public bool Disabled => string.Equals(enabled?.Value, "false", StringComparison.OrdinalIgnoreCase);
        public bool ModernTarget { get; }
        public bool LegacyTarget { get; }

        public DoorstopConfiguration(string path)
        {
            using (var reader = new StreamReader(path, new UTF8Encoding(false, true), true))
            {
                try { text = reader.ReadToEnd(); }
                catch (DecoderFallbackException) { throw Invalid(); }
                encoding = reader.CurrentEncoding;
            }
            var headers = Regex.Matches(text, @"^[ \t]*\[(General|UnityDoorstop)\][ \t]*\r?$", Options);
            if (headers.Count != 1) throw Invalid();
            var start = headers[0].Index + headers[0].Length;
            var next = new Regex(@"^[ \t]*\[", Options).Match(text, start);
            var body = text.Substring(start, (next.Success ? next.Index : text.Length) - start);
            var switches = Regex.Matches(body, @"^[ \t]*enabled[ \t]*=[ \t]*([^\r\n]*)", Options);
            var targets = Regex.Matches(body, @"^[ \t]*(target_?assembly)[ \t]*=[ \t]*([^\r\n]*)", Options);
            if (targets.Count > 1) throw Invalid();
            if (targets.Count == 1)
            {
                var target = targets[0].Groups[2].Value.Trim().Trim('"').Replace('/', '\\');
                if (!target.Equals(@"BepInEx\core\BepInEx.Preloader.dll", StringComparison.OrdinalIgnoreCase))
                    throw new UserError("游戏里装着别的 mod 工具，它也在用 winhttp.dll，会和本插件冲突。请先卸掉那个工具");
                ModernTarget = headers[0].Groups[1].Value.Equals("General", StringComparison.OrdinalIgnoreCase)
                    && targets[0].Groups[1].Value.Equals("target_assembly", StringComparison.OrdinalIgnoreCase);
            }
            LegacyTarget = targets.Count == 1 && headers[0].Groups[1].Value.Equals("UnityDoorstop", StringComparison.OrdinalIgnoreCase)
                && targets[0].Groups[1].Value.Equals("targetAssembly", StringComparison.OrdinalIgnoreCase);
            if (switches.Count == 0) return; // Doorstop 默认启用
            if (switches.Count != 1) throw Invalid();
            var value = switches[0].Groups[1];
            var flag = Regex.Match(value.Value, @"^(true|false)[ \t]*(?:[#;].*)?$", Options);
            if (!flag.Success) throw Invalid();
            enabled = flag.Groups[1];
            switchIndex = start + value.Index;
        }

        readonly int switchIndex;

        public byte[] Enable()
        {
            var result = text.Remove(switchIndex, enabled.Length).Insert(switchIndex, "true");
            using (var buffer = new MemoryStream())
            {
                var preamble = encoding.GetPreamble();
                buffer.Write(preamble, 0, preamble.Length);
                var bytes = encoding.GetBytes(result);
                buffer.Write(bytes, 0, bytes.Length);
                return buffer.ToArray();
            }
        }

        static FormatException Invalid() => new FormatException("无法识别 doorstop_config.ini，已保留原件，请恢复正常的 BepInEx 5 配置后重试");
    }
}
