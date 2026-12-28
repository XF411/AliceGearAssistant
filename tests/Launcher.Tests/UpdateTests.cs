using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;

namespace AliceGearAssistant.Launcher.Tests
{
    /// <summary>检查新版本：发布列表全是编的，不联网。</summary>
    static class UpdateTests
    {
        static void Check(string name, bool ok, string saw = null) => Program.Check(name, ok, saw);

        /// <summary>发布接口里的一项。</summary>
        public static object Item(string tag, string body = "", bool test = false, bool draft = false, string at = "2026-12-20T03:00:00Z") =>
            new Dictionary<string, object> { ["tag_name"] = tag, ["body"] = body, ["prerelease"] = test, ["draft"] = draft, ["published_at"] = at, ["html_url"] = "https://example.com/别打开这个" };

        /// <summary>像 GitHub 那样一页 100 条。asked 记下要过哪几页。</summary>
        public static Func<int, Task<string>> Serve(IEnumerable<object> all, List<int> asked = null) => page =>
        {
            asked?.Add(page);
            return Task.FromResult(Json.Write(all.Skip((page - 1) * 100).Take(100).ToList()));
        };

        /// <summary>从 last 到 first 的测试版，新的在前。</summary>
        public static List<object> Betas(int last, int first) => Enumerable.Range(first, last - first + 1).Reverse().Select(i => Item("v0.1.0-beta." + i, "## 更新内容\n\n- 第 " + i + " 版改的", true)).ToList();

        static List<Release> Newer(string current, Func<int, Task<string>> fetch) => UpdateCheck.Newer(current, fetch).GetAwaiter().GetResult();
        static string Versions(IEnumerable<Release> r) => string.Join(",", r.Select(x => x.Version));
        static string Text(string body) => string.Join("\n", ReleaseNotes.Read(body));

        public static void Run()
        {
            Picking();
            Trouble();
            Notes();
        }

        static void Picking()
        {
            var far = Newer("0.1.0-beta.3", Serve(Betas(33, 1)));
            Check("隔了 30 版，一版不漏，从新到旧", Versions(far) == string.Join(",", Enumerable.Range(4, 30).Reverse().Select(i => "0.1.0-beta." + i)), Versions(far));
            Check("每一版都是自己的内容", far.All(r => string.Join("", r.Notes) == "・第 " + r.Version.Split('.').Last() + " 版改的") && far.All(r => r.Date == "2026-12-20"), far[0].Notes[0] + far[0].Date);

            var asked = new List<int>();
            var many = Newer("0.1.0-beta.1", Serve(Betas(251, 1), asked));
            Check("翻页也不漏", many.Count == 250 && many[0].Version == "0.1.0-beta.251" && many.Last().Version == "0.1.0-beta.2" && string.Join(",", asked) == "1,2,3", many.Count + " " + string.Join(",", asked));
            asked.Clear();
            Newer("0.1.0-beta.240", Serve(Betas(251, 1), asked));
            Check("翻到当前版本就不再翻", string.Join(",", asked) == "1", string.Join(",", asked));
            asked.Clear();
            Check("刚好满一页时再看一页", Newer("0.1.0-beta.1", Serve(Betas(101, 2), asked)).Count == 100 && string.Join(",", asked) == "1,2", string.Join(",", asked));
            var shifted = Betas(102, 1);
            shifted.Insert(100, shifted[99]);
            Check("翻页途中发了新版，重复的只算一次", Newer("0.1.0-beta.1", Serve(shifted)).Count == 101);

            var mixed = new[] { Item("v0.1.0-beta.9"), Item("0.1.0-beta.11"), Item("v0.1.0-beta.10"), Item("v0.1.0"), Item("v0.2.0-beta.1", test: true) };
            Check("beta.10 比 beta.9 新，标签有没有 v 都认", Versions(Newer("0.1.0-beta.8", Serve(mixed))) == "0.2.0-beta.1,0.1.0,0.1.0-beta.11,0.1.0-beta.10,0.1.0-beta.9", Versions(Newer("0.1.0-beta.8", Serve(mixed))));
            Check("当前是 beta.9 时只剩更新的", Versions(Newer("0.1.0-beta.9", Serve(mixed))) == "0.2.0-beta.1,0.1.0,0.1.0-beta.11,0.1.0-beta.10");
            var formal = new[] { Item("v0.3.0-beta.1"), Item("v0.2.1", test: true), Item("v0.2.0"), Item("v0.1.1"), Item("v0.1.0"), Item("v0.1.0-beta.12") };
            Check("当前是正式版时跳过测试版", Versions(Newer("0.1.0", Serve(formal))) == "0.2.0,0.1.1", Versions(Newer("0.1.0", Serve(formal))));
            var odd = new[] { Item("latest"), Item(""), Item("v9"), Item("9.9.9.9"), Item("说明"), Item("v5.0.0", draft: true), Item("v0.1.1") };
            Check("跳过草稿和认不出的标签", Versions(Newer("0.1.0", Serve(odd))) == "0.1.1", Versions(Newer("0.1.0", Serve(odd))));
            Check("没有新版本", Newer("0.1.0-beta.9", Serve(Betas(9, 1))).Count == 0 && Newer("0.1.0", Serve(new object[0])).Count == 0);
            Check("日期写得不对就空着", Newer("0.1.0", Serve(new[] { Item("v0.1.1", at: "昨天") }))[0].Date == "");
        }

        static void Trouble()
        {
            var fetch = UpdateCheck.Fetch;
            var current = UpdateCheck.Current;
            var lines = new List<string>();
            var log = new Journal("-test");
            log.Added += l => lines.Add(l.Level + " " + l.Text);
            // 查不到时要安静：没有结果，日志里只多一行，也不是警告
            void Quiet(string name, Func<int, Task<string>> from, string say)
            {
                lines.Clear();
                UpdateCheck.Fetch = from;
                var found = UpdateCheck.Find(log).GetAwaiter().GetResult();
                Check(name, found.Count == 0 && lines.Count == 1 && lines[0].StartsWith("info ") && lines[0].Contains(say), found.Count + " " + string.Join("|", lines));
            }

            UpdateCheck.Current = "0.1.0-beta.1";
            var requests = 0;
            var enabled = false;
            var many = Serve(Betas(251, 1));
            UpdateCheck.Fetch = page => { requests++; enabled = false; return many(page); };
            Check("未开启不取第一页", UpdateCheck.Find(log, () => enabled).GetAwaiter().GetResult().Count == 0 && requests == 0);
            enabled = true;
            Check("取到第一页时已关闭，不再翻页也不弹窗", UpdateCheck.Find(log, () => enabled).GetAwaiter().GetResult().Count == 0 && requests == 1);
            Quiet("中途一页失败，不给缺了几版的清单", page => page == 2 ? throw new HttpRequestException("GitHub 返回 502") : many(page), "502");
            Quiet("中途一页看不懂也一样", page => page == 3 ? Task.FromResult("{\"message\":\"rate limit\"}") : many(page), "没查到");
            Quiet("翻满 10 页还没到头", Serve(Betas(1200, 1)), "没翻到头");
            Quiet("404", _ => throw new HttpRequestException("GitHub 返回 404"), "404");
            Quiet("没网", _ => throw new HttpRequestException("发送请求时出错。", new System.Net.WebException("连不上")), "连不上");
            Quiet("超时", _ => throw new TaskCanceledException(), "10 秒没有回应");
            foreach (var junk in new[] { "", "<html>登录</html>", "null", "\"字符串\"", "{\"message\":\"Not Found\"}", "[{", "锟斤拷\u0000\ud800" }) Quiet("乱码内容 " + junk, _ => Task.FromResult(junk), "没查到");
            Quiet("数组里全是不认识的东西", _ => Task.FromResult("[1,null,\"x\",[],{},{\"tag_name\":5,\"body\":[]}]"), "没有新版本");
            UpdateCheck.Current = "看不懂的版本";
            Quiet("自己的版本号认不出来时不提示", Serve(Betas(9, 1)), "没有新版本");
            UpdateCheck.Current = "0.1.0-beta.1";
            UpdateCheck.Fetch = Serve(new[] { Item("v0.1.0-beta.3", "# 甲" + new string(' ', 50000) + "乙"), Item("v0.1.0-beta.2", "丙") });
            Check("某一版写得很怪，不影响查到新版本", UpdateCheck.Find(log).GetAwaiter().GetResult().Count == 2, lines.Last());

            var opened = new List<string>();
            var browse = UpdateCheck.Browse;
            UpdateCheck.Browse = opened.Add;
            UpdateCheck.OpenPage();
            Check("只打开写死的发布页", opened.Single() == "https://github.com/XF411/AliceGearAssistant/releases", opened.FirstOrDefault());
            string said = null;
            UpdateCheck.Browse = _ => throw new System.ComponentModel.Win32Exception(1155);
            try { UpdateCheck.OpenPage(); } catch (UserError e) { said = e.Message; }
            Check("打不开浏览器时把网址告诉人", said?.Contains("https://github.com/XF411/AliceGearAssistant/releases") == true, said);
            UpdateCheck.Browse = browse;
            UpdateCheck.Fetch = fetch;
            UpdateCheck.Current = current;
        }

        static void Notes()
        {
            const string none = "这一版没有写修改内容";
            var sum = new string('a', 32) + new string('0', 32);
            void Same(string name, string body, string want) { var saw = Text(body); Check(name, saw == want, saw); }

            Same("只取“更新内容”那一段，到同级标题为止", "前言\n\n## 更新内容\n- 甲\n### 小标题\n- 乙\n\n## 校验值\n" + sum, "・甲\n小标题\n・乙");
            Same("更高级的标题也算结束", "### 更新内容\r\n甲\r\n# 其他\r\n乙", "甲");
            Same("标题写法不同也认", "## **更新内容**： ##\n甲\n## 别的", "甲");
            Same("标题前面有图案也认", "## ✨️ 更新内容\n甲\n## 别的", "甲");
            Same("标题收尾的 # 去掉，别的 # 留着", "# 甲 ##\n# 乙#\n# 丙 # #  \n# C#\n#\n###\n#丁\n####### 戊", "甲\n乙#\n丙 #\nC#\n#丁\n####### 戊");
            Same("代码块里的不算标题", "```\n## 更新内容\n假的\n```\n## 更新内容\n真的", "真的");
            Same("没有“更新内容”就整篇，去掉校验值", "# 0.1.0-beta.4\n\n修好了甲。\n\n- 文件 a.zip：" + sum + "\n- 乙\n\n## 校验值\n\n| 文件 | SHA-256 |\n|---|---|\n| a.zip | `" + sum.ToUpperInvariant() + "` |\n\n## 注意\n丙", "0.1.0-beta.4\n修好了甲。\n・乙\n注意\n丙");
            Same("带子标题的校验小节也整节去掉", "甲\n## 校验\n### a.zip\n" + sum + "\n### b.zip\n```\n" + sum + "  b.zip\n```\n", "甲");
            Same("校验小节里还有别的话就留着", "## 下载\n请核对来源。\nSHA-256：" + sum, "下载\n请核对来源。");
            Same("65 位的不是校验值", "甲 " + sum + "0", "甲 " + sum + "0");
            foreach (var empty in new[] { "", " \n\n ", "SHA-256：`" + sum + "`", "**SHA-256**\n\na.zip\n" + sum, "## 校验值\n" + sum, "## 更新内容\n\n## 其他\n甲" }) Same("没写修改内容 " + empty.Replace("\n", "\\n"), empty, none);

            Same("去掉加粗、代码和链接标记", "修了 **甲 `乙`**，见 [说明 **丙**](https://example.com/a_(b) \"题\")、![图](x.png)、__丁__、``a`b``", "修了 甲 乙，见 说明 丙、图、丁、a`b");
            Same("不认识的原样留着", "2 * 3 * 4，foo__bar__baz，C:\\a_b\\c，[没有地址]，**没有结尾，`一半\n> 引用\n| 表 | 格 |\n***\n1.5 倍", "2 * 3 * 4，foo__bar__baz，C:\\a_b\\c，[没有地址]，**没有结尾，`一半\n> 引用\n| 表 | 格 |\n***\n1.5 倍");
            Same("代码里的标记不动", "`**甲**` 和\n```txt\n- **乙**\n# 丙\n```\n丁", "**甲** 和\n- **乙**\n# 丙\n丁");
            Same("列表", "- 甲\n  - 乙\n    接着写\n* 丙\n+ 丁\n1. 戊\n2) 己", "・甲\n・乙\n接着写\n・丙\n・丁\n1. 戊\n2) 己");
            Check("列表的缩进", string.Join(",", ReleaseNotes.Read("- 甲\n    - 乙\n      接着写\n- 丙\n\n丁").Select(l => l.Indent)) == "0,16,32,0,0", string.Join(",", ReleaseNotes.Read("- 甲\n    - 乙\n      接着写\n- 丙\n\n丁").Select(l => l.Indent)));
            const string html = "<b>粗</b><color=red>红</color><size=99>大</size> <script>alert(1)</script> &lt;a href=\"x\"&gt; <!-- 注释 --> https://example.com {Binding X}";
            Same("网页和富文本标签只当文字", html, html);
            var random = new Random(411);
            var huge = string.Concat(Enumerable.Range(0, 60000).Select(i => (char)random.Next(0x4e00, 0x9fa5)));
            Check("超长一段一个字不少", Text("## 更新内容\n" + huge) == huge);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            foreach (var hard in new[] { new string('*', 50000), new string('`', 50000) + "a", string.Concat(Enumerable.Repeat("`a``b", 10000)), new string('[', 50000), string.Concat(Enumerable.Repeat("**a", 20001)), "#" + new string(' ', 50000) + "a", new string(' ', 50000) })
                Check("难匹配的内容也不丢字 " + hard.Substring(0, 6), ReleaseNotes.Read(hard).Count == 1);
            foreach (var hard in new[] { "a" + new string(' ', 50000) + "b", "a" + string.Concat(Enumerable.Repeat(" #", 30000)) + "b", "a" + new string('#', 50000) + "b", "a" + new string('-', 50000) + "b" })
                Same("难匹配的标题也不丢字 " + hard.Substring(0, 6), "# " + hard, hard);
            Check("难匹配的内容不会卡住", clock.Elapsed.TotalSeconds < 15, clock.Elapsed.TotalSeconds.ToString("0.0") + " 秒");
        }
    }
}
