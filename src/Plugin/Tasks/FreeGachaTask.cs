using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace AliceGearAssistant
{
    /// <summary>
    /// 只抽服务器标成“现在免费”的选拔，只点免费按钮。
    /// 花付费货币的确认窗用的是另一个预制体，在禁止名单里，就算点错也只会取消。
    /// </summary>
    public sealed class FreeGachaTask : DailyTask
    {
        static readonly ApiGroup api = new ApiGroup("选拔页");
        static readonly GameMember manager = api.Type("Pages.Frame.GachaTop.MainPage").Member("GachaMngr");
        static readonly GameType Manager = api.Type("Pages.Frame.GachaTop.GachaManager");
        static readonly GameMember gachas = Manager.Member("GachaList");
        static readonly GameMember current = Manager.Member("CurGacha");
        static readonly GameType Gacha = api.Type("Pages.Frame.GachaTop.GachaManager+GachaInfo");
        static readonly GameMember id = Gacha.Member("id");
        static readonly GameMember isFree = Gacha.Member("IsFirstTimeFree");
        static readonly GameMember isOpen = Gacha.Member("isBegun");
        static readonly GameMember festaOnly = Gacha.Member("isFestaOnly");
        static readonly GameMember expireAt = Gacha.Member("expireAt");
        static readonly GameMember mode = Gacha.Member("mode");

        static readonly GameType MenuPage = api.Type("Pages.Frame.GachaTop.SubPages.Menu.Main");
        static readonly GameMember menuList = MenuPage.Member("holder_");
        static readonly GameType Banner = api.Type("Pages.Frame.GachaTop.SubPages.Menu.Holder.ElemInfoBannerOne");
        static readonly GameMember bannerGacha = Banner.Member("info");
        static readonly GameType Folder = api.Type("Pages.Frame.GachaTop.SubPages.Menu.Holder.ElemInfoBannerFolder");
        static readonly GameMember folderOpen = Folder.Member("IsOpen");
        static readonly GameMember folderBanners = Folder.Member("banners_");

        static readonly GameType ViewPage = api.Type("Pages.Frame.GachaTop.SubPages.GachaView.Main");
        static readonly GameType Footer = api.Type("Pages.Frame.GachaTop.SubPages.GachaView.CategoryRoot.GachaFooter1stFree");
        static readonly GameMember freeButton = Footer.Member("freePlayBtn_");
        static readonly GameType Confirm = api.Type("Pages.Frame.GachaTop.GachaPlayWin.Body");
        static readonly GameMember confirmText = Confirm.Member("descLbl_");
        static readonly GameMember bannerName = Gacha.Member("Name");
        static readonly GameMethod message = api.Type("Configs").Method("getMessageStr", typeof(string));
        static readonly GameMember receipt = Manager.Member("GachaResult");
        static readonly GameType Receipt = api.Type("Pages.Frame.GachaTop.GachaManager+Result");
        static readonly GameMember prizes = Receipt.Member("prizes");
        static readonly GameMember cost = Receipt.Member("costType");
        static readonly GameMember confirmYes = Confirm.Member("yesBtn_");

        static readonly GameType MoviePage = api.Type("Pages.Frame.GachaTop.SubPages.Movie.Main");
        static readonly GameMember movieView = MoviePage.Member("view_");
        static readonly GameType Movie = api.Type("Pages.Frame.GachaTop.SubPages.Movie.ViewMovie");
        static readonly GameMember movieSkip = Movie.Member("skipBtn_");
        static readonly GameMember movieLoading = Movie.Member("waitShowNext_");
        static readonly GameType Result = api.Type("Pages.Frame.GachaTop.SubPages.Movie.ViewResult");
        static readonly GameMember resultBack = Result.Member("backBtn_");

        /// <summary>这几种要自己选奖励或能反复重抽，不替玩家决定。</summary>
        static readonly string[] skippedModes = { "Select", "Retry", "Tutorial" };

        public override string Id => "free_gacha";
        public override string Name => "免费选拔";
        public override string Desc => "只点免费的，不用票和货币";
        public override int Order => 50;
        public override float TimeoutSeconds => 900;
        public override ApiGroup[] Needs => new[] { api, ScrollList.Api };

        public override IEnumerator Run(TaskContext ctx)
        {
            if (!GameState.IsOpen("Gacha")) throw TaskEnd.Maintenance("选拔维护中");
            var tried = new HashSet<uint>();
            var skipped = 0;
            var total = 0;
            while (true)
            {
                ctx.Step("打开选拔页");
                yield return Ui.Click("打开选拔页", () => Home.Menu("tm_gacha"), () => MenuPage.Is(GameState.SubPage));
                yield return Ui.WaitIdle();

                var free = Free();
                if (free.FirstOrDefault(g => tried.Contains(id.Get<uint>(g))) != null) throw TaskEnd.Failed("抽过了，但游戏仍显示免费次数没用掉");
                var next = free.FirstOrDefault(CanPlay);
                skipped = free.Count(g => !CanPlay(g));
                if (next == null) break;

                tried.Add(id.Get<uint>(next));
                ctx.Step($"免费选拔第 {tried.Count} 次");
                yield return OpenBanner(next);
                yield return Play(next, count => total += count);
                // 回主页再进来，以服务器给的列表为准
                yield return Home.Go(ctx);
            }

            var note = skipped > 0 ? $"另有 {skipped} 个免费选拔要自己选奖励或在合集里，请手动抽" : "";
            if (tried.Count > 0) ctx.Finish(skipped > 0 ? Outcome.Blocked : Outcome.Done, $"免费选拔 {tried.Count} 批，共 {total} 个结果" + (note == "" ? "" : "；" + note));
            else if (skipped > 0) ctx.Finish(Outcome.Blocked, note);
            else ctx.Finish(Outcome.Nothing, "现在没有免费选拔");
        }

        static object Mgr => manager.Get(GameState.Page) ?? throw TaskEnd.Failed("选拔页不见了");
        static Component List() => menuList.Get<Component>(GameState.SubPage);

        static List<object> Free()
        {
            var now = (GameState.ServerTime ?? DateTimeOffset.Now).ToUnixTimeSeconds();
            return gachas.Get<Array>(Mgr).Cast<object>()
                .Where(g => isFree.Get<bool>(g) && isOpen.Get<bool>(g) && !festaOnly.Get<bool>(g) && expireAt.Get<long>(g) > now).ToList();
        }

        static bool CanPlay(object gacha) => !skippedModes.Contains(mode.Get(gacha).ToString()) && ScrollList.Items(List()).Any(e => IsBanner(e, gacha) || IsFolderOf(e, gacha));

        static bool IsBanner(object elem, object gacha) => Banner.Is(elem) && bannerGacha.Get(elem) == gacha;

        static bool IsFolderOf(object elem, object gacha) => Folder.Is(elem) && folderBanners.Get<Array>(elem).Cast<object>().Any(b => bannerGacha.Get(b) == gacha);

        static IEnumerator OpenBanner(object gacha)
        {
            bool Shown() => ScrollList.Items(List()).Any(e => IsBanner(e, gacha));
            if (!Shown()) yield return ScrollList.Tap("展开选拔分组", List, e => IsFolderOf(e, gacha) && !folderOpen.Get<bool>(e), Shown);
            yield return ScrollList.Tap("打开选拔", List, e => IsBanner(e, gacha), () => ViewPage.Is(GameState.SubPage));
        }

        public static bool MatchesConfirmation(string template, string banner, string actual)
        {
            if (string.IsNullOrWhiteSpace(template) || string.IsNullOrWhiteSpace(banner) || string.IsNullOrWhiteSpace(actual))
                return false;
            try
            {
                var expected = string.Format(template, banner);
                return expected == actual && expected != string.Format(template, "");
            }
            catch (FormatException) { return false; }
        }

        static IEnumerator Play(object gacha, System.Action<int> record)
        {
            Component Button() => freeButton.Get<Component>(Ui.Find(Footer));
            yield return Ui.Wait("免费按钮", () => ViewPage.Is(GameState.SubPage) && Ui.Clickable(Button()), 90);
            if (current.Get(Mgr) != gacha) throw TaskEnd.Failed("打开的不是要抽的选拔");
            yield return Ui.Click("免费选拔", Button, () => Windows.Top() != null);
            yield return Ui.Wait("选拔确认窗", () => Windows.Has(Confirm) && !Windows.Top().IsDanger);
            var dialog = Windows.Body(Confirm);
            var button = confirmYes.Get<Component>(dialog);
            void Validate()
            {
                var top = Windows.Top();
                if (!dialog || !button || top?.Ready != true || top.Body != dialog || top.IsDanger
                    || confirmYes.Get<Component>(dialog) != button || current.Get(Mgr) != gacha || !Free().Contains(gacha))
                    throw TaskEnd.Blocked("免费选拔或确认窗口已变化，没有提交");
                var template = message.Call<string>(null, "P_GCH_MSG_TOP_CR_NML_1ST_FREE_PLAY_CNFRM");
                var banner = bannerName.Get<string>(gacha);
                if (!MatchesConfirmation(template, banner, Peek.Get<string>(confirmText.Get(dialog), "text")))
                    throw TaskEnd.Blocked("确认内容与免费选拔不符，没有提交");
            }
            Validate();
            var before = receipt.Get(Mgr);
            yield return Ui.Click("确认免费选拔", () => button, () => !Windows.Has(Confirm), once: true, beforePress: Validate);
            yield return Ui.Wait("选拔演出", () => MoviePage.Is(GameState.SubPage) || Windows.Has(Windows.Dialog), 90);
            if (Windows.Has(Windows.Dialog)) throw TaskEnd.Failed("选拔没有成功：" + Windows.Text(Windows.Body(Windows.Dialog)));

            var after = receipt.Get(Mgr);
            if (after == null || after == before || cost.Get(after)?.ToString() != "FirstFree" || !(prizes.Get(after) is System.Array results) || results.Length == 0)
                throw TaskEnd.Blocked("未能核对免费选拔结果，未重复提交");
            record(results.Length);
            var limit = Clock.Now + 240;
            while (MoviePage.Is(GameState.SubPage))
            {
                Runner.ThrowIfStopping();
                if (Clock.Now > limit) throw TaskEnd.Failed("选拔演出 4 分钟还没结束");
                var view = movieView.Get<Component>(GameState.SubPage);
                // 抽完角色会说一句话，要点掉。这里没有教程进度，不会误推进
                if (Guide.Active) yield return Guide.Step();
                else if (Result.Is(view) && Ui.Clickable(resultBack.Get<Component>(view)))
                    yield return Ui.Click("离开选拔结果", () => resultBack.Get<Component>(view), () => !MoviePage.Is(GameState.SubPage));
                else if (Movie.Is(view) && !movieLoading.Get<bool>(view) && Ui.Clickable(movieSkip.Get<Component>(view)))
                    yield return Ui.Click("跳过演出", () => movieSkip.Get<Component>(view), () => movieView.Get(GameState.SubPage) as Component != view);
                else yield return 0.3f;
            }
        }
    }
}
