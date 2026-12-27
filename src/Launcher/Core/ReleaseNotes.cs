using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace AliceGearAssistant.Launcher
{
    /// <summary>修改内容里的一行，全是普通文字。</summary>
    public sealed class NoteLine
    {
        public string Text { get; set; }
        /// <summary>行首的“・”或序号，不是列表就是空的。</summary>
        public string Mark { get; set; } = "";
        public bool Title { get; set; }
        /// <summary>和上一行之间空开一点。</summary>
        public bool Gap { get; set; }
        /// <summary>左边缩进多少。</summary>
        public double Indent { get; set; }
        public override string ToString() => Mark + Text;
    }

    /// <summary>把 Markdown 写的发布说明变成一行行普通文字。只去掉认得的标记，其余原样留着，一个字都不丢。</summary>
    public static class ReleaseNotes
    {
        const string Wanted = "更新内容", Nothing = "这一版没有写修改内容";
        const double Step = 16;

        // 说明里写什么都可能，匹配太久就放弃，当成没匹配上，那一行原样显示
        static Regex Rule(string pattern) => new Regex(pattern, RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
        static Match Try(Regex rule, string text)
        {
            try { return rule.Match(text); }
            catch (RegexMatchTimeoutException) { return Match.Empty; }
        }
        static readonly Regex heading = Rule(@"^ {0,3}(#{1,6})(?:[ \t]+(.*))?$"), fence = Rule(@"^\s*(`{3,}(?=[^`]*$)|~{3,})(.*)$"), item = Rule(@"^(\s*)([-*+]|\d{1,9}[.)])[ \t]+(.*)$"),
            hash = Rule("(?<![0-9a-f])[0-9a-f]{64}(?![0-9a-f])"), leftover = Rule(@"^(?:[\W_]|SHA-?256|校验[值和码]?|哈希值?|摘要|文件名?|大小|[a-z0-9.-]{1,80}\.(?:zip|exe|dll))*$"),
            // 代码、图片和链接、两种加粗
            mark = Rule(@"(?<!`)(`+)(?!`)(?<code>.+?)(?<!`)\1(?!`)|!?\[(?<link>[^\[\]]*)\]\((?:[^()\s]|\([^()\s]*\))*(?:\s+""[^""]*"")?\)|\*\*(?=\S)(?<bold>.+?)(?<=\S)\*\*|(?<!\w)__(?=\S)(?<bold>.+?)(?<=\S)__(?!\w)");

        sealed class Raw
        {
            public string Text;
            /// <summary>几级标题，0 不是标题。</summary>
            public int Level;
            public bool Code;
            public bool Hashed => Try(hash, Text).Success;
            /// <summary>校验值删掉以后剩下的表头、文件名之类。</summary>
            public bool Leftover => Text.Length < 200 && Try(leftover, Text).Success;
        }

        public static List<NoteLine> Read(string body)
        {
            var all = Split(body);
            var at = all.FindIndex(l => l.Level > 0 && Bare(Plain(l.Text)) == Wanted);
            var lines = Show(at < 0 ? WithoutHashes(all) : all.Skip(at + 1).TakeWhile(l => l.Level == 0 || l.Level > all[at].Level));
            return lines.Count > 0 ? lines : new List<NoteLine> { new NoteLine { Text = Nothing } };
        }

        /// <summary>去掉两头的标点、空格和图案。</summary>
        static string Bare(string text)
        {
            int from = 0, to = text.Length;
            while (from < to && !char.IsLetterOrDigit(text[from])) from++;
            while (to > from && !char.IsLetterOrDigit(text[to - 1])) to--;
            return text.Substring(from, to - from);
        }

        /// <summary>标题可以用一串 # 收尾，前面有空格的才是。</summary>
        static string Closed(string title)
        {
            title = title.Trim();
            var rest = title.TrimEnd('#');
            return rest.Length > 0 && char.IsWhiteSpace(rest[rest.Length - 1]) ? rest.TrimEnd() : title;
        }

        static List<Raw> Split(string body)
        {
            var all = new List<Raw>();
            string open = null;
            foreach (var line in body.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            {
                var f = Try(fence, line);
                if (open == null && f.Success) { open = f.Groups[1].Value; continue; }
                if (open != null)
                {
                    if (f.Success && f.Groups[1].Value.StartsWith(open, StringComparison.Ordinal) && f.Groups[2].Value.Trim().Length == 0) open = null;
                    else all.Add(new Raw { Text = line, Code = true });
                    continue;
                }
                var h = Try(heading, line);
                all.Add(h.Success ? new Raw { Text = Closed(h.Groups[2].Value), Level = h.Groups[1].Length } : new Raw { Text = line });
            }
            return all;
        }

        /// <summary>去掉带校验值的行，以及除了校验值什么都没有的小节。</summary>
        static List<Raw> WithoutHashes(List<Raw> all)
        {
            var kept = new List<Raw>();
            for (var i = 0; i < all.Count; i++)
            {
                if (all[i].Level > 0)
                {
                    var end = all.FindIndex(i + 1, l => l.Level > 0 && l.Level <= all[i].Level);
                    var inside = all.GetRange(i + 1, (end < 0 ? all.Count : end) - i - 1);
                    if (inside.Any(l => l.Hashed) && inside.All(l => l.Level > 0 || l.Hashed || l.Leftover)) { i += inside.Count; continue; }
                }
                if (!all[i].Hashed) kept.Add(all[i]);
            }
            if (kept.Count < all.Count && kept.All(l => l.Leftover)) kept.Clear();
            return kept;
        }

        static List<NoteLine> Show(IEnumerable<Raw> raw)
        {
            var lines = new List<NoteLine>();
            var indents = new Stack<int>();
            var gap = false;
            foreach (var r in raw)
            {
                if (r.Text.Trim().Length == 0) { gap = true; continue; }
                var line = new NoteLine { Title = r.Level > 0, Gap = lines.Count > 0 && (gap || r.Level > 0) };
                gap = false;
                var m = r.Code || r.Level > 0 ? Match.Empty : Try(item, r.Text);
                if (m.Success)
                {
                    var indent = m.Groups[1].Value.Replace("\t", "    ").Length;
                    while (indents.Count > 0 && indents.Peek() >= indent) indents.Pop();
                    line.Indent = indents.Count * Step;
                    indents.Push(indent);
                    line.Mark = char.IsDigit(m.Groups[2].Value[0]) ? m.Groups[2].Value + " " : "・";
                    line.Text = Plain(m.Groups[3].Value);
                }
                else
                {
                    // 缩进着写的是上一条的后半段，和那一条的文字对齐
                    if (r.Level > 0 || !char.IsWhiteSpace(r.Text[0])) indents.Clear();
                    line.Indent = indents.Count * Step;
                    line.Text = r.Code ? r.Text.TrimEnd() : Plain(r.Text.Trim());
                }
                lines.Add(line);
            }
            return lines;
        }

        static string Plain(string text)
        {
            try { return mark.Replace(text, m => m.Groups["code"].Success ? m.Groups["code"].Value : Plain(m.Groups["link"].Success ? m.Groups["link"].Value : m.Groups["bold"].Value)); }
            catch (RegexMatchTimeoutException) { return text; }
        }
    }
}
