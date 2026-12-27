using System;
using System.Text.RegularExpressions;

namespace AliceGearAssistant.Launcher
{
    /// <summary>比较发行版和预发行版。beta.10 排在 beta.9 后，正式版排在同号测试版后。</summary>
    public static class ReleaseVersion
    {
        static readonly Regex Syntax = new Regex(@"^(\d+\.\d+\.\d+)(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?(?:\+[\w.-]+)?$");

        /// <summary>发布标签里的版本号，开头的 v 可有可无；认不出是 null。</summary>
        public static string FromTag(string tag)
        {
            var m = Syntax.Match(tag.TrimStart('v', 'V'));
            return m.Success && Version.TryParse(m.Groups[1].Value, out _) ? m.Value : null;
        }

        /// <summary>是不是 beta 之类的测试版。</summary>
        public static bool IsTest(string version) => Syntax.Match(version).Groups[2].Success;

        public static bool Newer(string installed, string bundled)
        {
            var a = Syntax.Match(installed ?? "");
            var b = Syntax.Match(bundled ?? "");
            if (!a.Success || !b.Success || !Version.TryParse(a.Groups[1].Value, out var x)
                || !Version.TryParse(b.Groups[1].Value, out var y)) return false;
            if (x != y) return x > y;
            if (!a.Groups[2].Success || !b.Groups[2].Success) return b.Groups[2].Success;
            var left = a.Groups[2].Value.Split('.');
            var right = b.Groups[2].Value.Split('.');
            for (int i = 0; i < Math.Min(left.Length, right.Length); i++)
            {
                if (left[i] == right[i]) continue;
                var n = ulong.TryParse(left[i], out var l);
                var m = ulong.TryParse(right[i], out var r);
                if (n != m) return m;
                if (!n) return string.CompareOrdinal(left[i], right[i]) > 0;
                if (l != r) return l > r;
            }
            return left.Length > right.Length;
        }
    }
}
