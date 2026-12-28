using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace AliceGearAssistant
{
    /// <summary>武装拍卖所每日、每周货架上价格为 0 的商品。有价格的一律不碰。</summary>
    public sealed class GearShopTask : DailyTask
    {
        static readonly ApiGroup api = new ApiGroup("武装拍卖所窗");
        static readonly GameType Window = api.Type("Common.AnotherGearShop.Window.Body");
        static readonly GameMember tabs = Window.Member("tabFade_");
        static readonly GameMember tabBar = Window.Member("tabBtn_");
        static readonly GameMember list = api.Type("Common.AnotherGearShop.Window.TabElem").Member("holder_");
        static readonly GameType TabBar = api.Type("Common.UI.TabButton.Root");
        static readonly GameMember tabButtons = TabBar.Member("elements_");
        static readonly GameMember currentTab = TabBar.Member("selectedIndex");
        static readonly GameType Goods = api.Type("Common.AnotherGearShop.Window.Holder.ElemInfo");
        static readonly GameMember cost = Goods.Member("CostAmount");
        static readonly GameMember remain = Goods.Member("RemainCount");
        static readonly GameMember unavailable = Goods.Member("IsVisibleMask");
        static readonly GameType Purchase = api.Type("Common.AnotherGearShop.PurchaseWin.Body");
        static readonly GameMember unitCost = Purchase.Member("effect_");
        static readonly GameMember submit = Purchase.Member("submitBtn_");

        static readonly string[] tabNames = { "每日", "每周" };

        public override string Id => "gear_shop_free";
        public override string Name => "武装拍卖所 免费品";
        public override string Desc => "价格为 0 的商品，有就领";
        public override int Order => 60;
        public override ApiGroup[] Needs => new[] { api, ScrollList.Api };

        public override IEnumerator Run(TaskContext ctx)
        {
            if (!GameState.Flag("gear_tuning_shop_unlock")) throw TaskEnd.Locked("武装拍卖所还没解锁，要继续推主线");
            if (!GameState.IsOpen("GearShop")) throw TaskEnd.Maintenance("武装拍卖所维护中");

            ctx.Step("打开武装拍卖所");
            yield return Ui.Click("打开武装拍卖所", () => Home.Header("anotherGearShopBtn_"), () => Windows.All().Any(w => Window.Is(w.Body)));
            // 有新装备时会先弹介绍图
            yield return Windows.CloseUntil(Window);

            var bought = 0;
            for (var tab = 0; tab < tabNames.Length; tab++)
            {
                while (Free(tab) is var left && left > 0)
                {
                    ctx.Step($"领取{tabNames[tab]}免费品，还有 {left} 件");
                    yield return SelectTab(tab);
                    yield return Take(tab);
                    if (Free(tab) >= left) throw TaskEnd.Failed("领了免费品，但剩余数量没变");
                    bought += left - Free(tab);
                }
            }
            yield return Windows.CloseAll();
            if (bought > 0) ctx.Finish(Outcome.Done, $"领了 {bought} 件免费品");
            else ctx.Finish(Outcome.Nothing, "今天没有免费品");
        }

        static Component Body => Windows.Body(Window) ?? throw TaskEnd.Failed("武装拍卖所窗口不见了");
        static Component Holder(int tab) => list.Get<Component>(tabs.Get<Array>(Body).GetValue(tab));
        static bool IsFree(object goods) => cost.Get<long>(goods) == 0 && remain.Get<long>(goods) > 0 && !unavailable.Get<bool>(goods);
        static int Free(int tab) => (int)ScrollList.Items(Holder(tab)).Where(IsFree).Sum(g => remain.Get<long>(g));

        static IEnumerator SelectTab(int tab)
        {
            Component Bar() => tabBar.Get<Component>(Body);
            if (currentTab.Get<int>(Bar()) == tab) yield break;
            yield return Ui.Tap("切到" + tabNames[tab], () => tabButtons.Get<Array>(Bar()).GetValue(tab) as Component, Bar, () => currentTab.Get<int>(Bar()) == tab);
            yield return 0.6f;
        }

        /// <summary>领一件。只剩 1 件时问“是/否”，多件时开数量窗，默认就是 1 件。</summary>
        static IEnumerator Take(int tab)
        {
            yield return ScrollList.Tap("选免费品", () => Holder(tab), IsFree, () => Windows.Has(Windows.Dialog) || Windows.Has(Purchase));
            if (Windows.Has(Purchase))
            {
                var dialog = Windows.Body(Purchase);
                var button = submit.Get<Component>(dialog);
                void CheckFree()
                {
                    if (!dialog || !button || Windows.Top()?.Body != dialog || Windows.Body(Purchase) != dialog
                        || submit.Get<Component>(dialog) != button || unitCost.Get<int>(dialog) != 0)
                        throw TaskEnd.Blocked("无法确认原商品仍为免费，未领取");
                }
                CheckFree();
                yield return Ui.Click("领取", () => button, () => !Windows.Has(Purchase), once: true, beforePress: CheckFree);
            }
            else yield return Windows.Answer("领取免费品", true);
            yield return Ui.Wait("领取结果", () => GameState.BusyReason == null && !Window.Is(Windows.Top()?.Body), 30);
            yield return Windows.CloseUntil(Window);
        }
    }
}
