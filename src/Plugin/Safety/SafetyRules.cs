using System;
using System.Linq;

namespace AliceGearAssistant
{
    /// <summary>碰了会花付费货币、花真钱或造成不可逆损失的窗口和按钮。只有判断，不碰游戏，方便测试。</summary>
    public static class SafetyRules
    {
        /// <summary>这些窗口，以及同一命名空间下的，只允许点关闭或取消。写确切的类名，启动时会核对还在不在。</summary>
        public static readonly string[] Windows =
        {
            "Common.CaratPaymentWin.Body",
            "Common.GemShopWin.Body",
            "Common.BattleWindow.BattleContinueWindow",
            "Pages.Frame.ArmamentTop.SubPages.ArmamentList.OverCapacity.Body",
            "Pages.Frame.GachaTop.BuckUpCeilWin.Body",
            "Pages.Frame.GachaTop.GachaSelectWin.Body",
            "Pages.Frame.GachaTop.GachaSelectPlayWin.Body",
            "Pages.Frame.GachaTop.SubPages.GachaView.CategoryRoot.CosExchangeWin.Body",
            "Pages.Frame.GachaTop.SubPages.GachaView.CategoryRoot.BulkCosConfirmWin.Body",
            "Pages.Frame.GachaTop.SubPages.GachaView.CategoryRoot.SetCosConfirmWin.Body",
            "Pages.Frame.HomeTop.AnalyzeWin.CautionSellWindow.Body",
            "Pages.Frame.HomeTop.AnalyzeWin.TimeShortCutWindow.Body",
            "Pages.Frame.QuestTop.SubPages.FrontierMap.Windows.PaymentWin.Body",
        };

        /// <summary>同一个类既有付费也有免费用法时，按预制体名区分。</summary>
        static readonly string[] prefabs = { "GachaCaratPlayWindow" };

        /// <summary>任何时候都不点的按钮，按物体名。</summary>
        static readonly string[] buttons = { "addGemBtn", "GemBtn", "SaleBtn", "cacheBtn" };

        /// <summary>任何时候都不点的按钮，按所在类和字段名。</summary>
        public static readonly string[][] ButtonFields =
        {
            new[] { "Pages.Frame.HomeTop.AnalyzeWin.AnalyzeReserveWindow", "fullChargeBtn_" },
            new[] { "Pages.Frame.HomeTop.AnalyzeWin.AnalyzeReserveWindow", "sellButton_" },
            new[] { "Pages.Frame.HomeTop.AnalyzeWin.AnalyzeWindow", "fullChargeBtn_" },
            new[] { "Pages.Frame.HomeTop.AnalyzeWin.AnalyzeWindow", "sellButton_" },
            new[] { "BattleUI.Fx.BattleFailed", "continueButton_" },
            // 跳过没看的剧情直接开放下一部，不能撤销，留给玩家自己决定
            new[] { "Pages.Frame.QuestTop.SubPages.StoryTop.Main", "openPartButton_" },
            new[] { "Title.TitleUI", "cacheClearBtn_" },
            new[] { "Title.TitleUI", "accountBtn_" },
        };

        /// <summary>objectName 是窗口内容的物体名，带不带 (Clone) 都行。</summary>
        public static bool IsDangerWindow(string bodyType, string objectName) =>
            Windows.Any(w => bodyType.StartsWith(w.Substring(0, w.LastIndexOf('.') + 1), StringComparison.Ordinal))
            || prefabs.Any(p => Clean(objectName).Equals(p, StringComparison.OrdinalIgnoreCase));

        public static bool IsDangerButton(string objectName) =>
            buttons.Any(b => Clean(objectName).Equals(b, StringComparison.OrdinalIgnoreCase));

        static string Clean(string name) => (name ?? "").Replace("(Clone)", "").Trim();
    }

    /// <summary>付费货币只许不变或变多。没登录时读不到余额，重新登录后从新余额算起。</summary>
    public sealed class GemGuard
    {
        long? last;

        /// <summary>正常返回 null，变少了返回说明。</summary>
        public string Check(long? gem)
        {
            var before = last;
            last = gem;
            return before.HasValue && gem.HasValue && gem < before
                ? $"付费货币（カラット）从 {before} 减到 {gem}，已停止全部任务，请检查"
                : null;
        }
    }
}
