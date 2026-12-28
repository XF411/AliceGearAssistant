using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;

namespace AliceGearAssistant.Launcher
{
    /// <summary>向 GitHub 查有没有新版本。查不到就当没有，不影响启动。</summary>
    public static class UpdateCheck
    {
        // 地址写死，不用接口返回的
        const string Repo = "XF411/AliceGearAssistant";
        const string Page = "https://github.com/" + Repo + "/releases";
        const int PageSize = 100, MaxPages = 10;

        /// <summary>取发布列表的第几页。测试时换成假的，不联网。</summary>
        public static Func<int, Task<string>> Fetch { get; set; } = Download;
        /// <summary>用浏览器打开网页。测试时换掉。</summary>
        public static Action<string> Browse { get; set; } = url => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
        public static string Current { get; set; } = Installer.Version;

        static async Task<string> Download(int page)
        {
            using (var http = new HttpClient(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(10) })
            {
                // 只说明是哪个程序。不带令牌、版本和电脑的信息
                http.DefaultRequestHeaders.Add("Accept", "application/vnd.github+json");
                http.DefaultRequestHeaders.Add("User-Agent", "AliceGearAssistant");
                using (var response = await http.GetAsync($"https://api.github.com/repos/{Repo}/releases?per_page={PageSize}&page={page}").ConfigureAwait(false))
                {
                    if (!response.IsSuccessStatusCode) throw new HttpRequestException("GitHub 返回 " + (int)response.StatusCode);
                    return await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                }
            }
        }

        /// <summary>比当前版本新的每一版，从新到旧。没有新版本或没查到都是空的，只在日志里留一行。</summary>
        public static async Task<List<Release>> Find(Journal log, Func<bool> enabled = null)
        {
            if (enabled?.Invoke() == false) return new List<Release>();
            try
            {
                // 查询尚未结束时也允许关掉开关。不再取下一页，已经到达的结果也不展示。
                var fetch = Fetch;
                var found = await Task.Run(() => Newer(Current, page => enabled?.Invoke() == false ? Task.FromResult("[]") : fetch(page)));
                if (enabled?.Invoke() == false) return new List<Release>();
                log.Info(found.Count == 0 ? "检查过了，没有新版本" : $"有新版本 {found[0].Version}，当前是 {Current}");
                return found;
            }
            // 什么原因都一样：这只是个提醒，不能因为它打不开程序
            catch (Exception e)
            {
                log.Info($"这次没查到有没有新版本（{(e is TaskCanceledException ? "10 秒没有回应" : (e.InnerException ?? e).Message.TrimEnd('。', '.'))}），不影响使用");
                return new List<Release>();
            }
        }

        /// <summary>中途哪一页没取到就整个算没查到，抛异常：不能给人看一份缺了几版的清单。</summary>
        public static async Task<List<Release>> Newer(string current, Func<int, Task<string>> fetch)
        {
            var found = new Dictionary<string, Release>();
            var reached = false;
            for (var page = 1; !reached; page++)
            {
                if (page > MaxPages) throw new FormatException("版本太多，没翻到头");
                if (!(Json.Parse(await fetch(page).ConfigureAwait(false)) is List<object> items)) throw new FormatException("返回的不是发布列表");
                reached = items.Count < PageSize;
                foreach (var item in items)
                {
                    var version = ReleaseVersion.FromTag(item.Text("tag_name"));
                    if (version == null || item.Flag("draft")) continue;
                    if (!ReleaseVersion.Newer(version, current)) { reached = true; continue; }
                    if (!ReleaseVersion.IsTest(current) && (ReleaseVersion.IsTest(version) || item.Flag("prerelease"))) continue;
                    // 翻页途中正好发了新版，上一页末尾的会在下一页再出现一次
                    found[version] = new Release
                    {
                        Version = version,
                        Date = DateTimeOffset.TryParse(item.Text("published_at"), out var at) ? at.LocalDateTime.ToString("yyyy-MM-dd") : "",
                        Notes = ReleaseNotes.Read(item.Text("body")),
                    };
                }
            }
            return found.Values.OrderBy(r => r.Version, Comparer<string>.Create((a, b) => ReleaseVersion.Newer(a, b) ? -1 : ReleaseVersion.Newer(b, a) ? 1 : 0)).ToList();
        }

        public static void OpenPage()
        {
            try { Browse(Page); }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception || e is System.IO.FileNotFoundException) { throw new UserError("没能打开浏览器，请自己打开这个网址：\n" + Page); }
        }
    }
}
