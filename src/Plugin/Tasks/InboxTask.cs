using System.Collections;
using UnityEngine;

namespace AliceGearAssistant
{
    /// <summary>收件箱：全部领取。领完重新打开一次，以服务器的列表为准。</summary>
    public sealed class InboxTask : DailyTask
    {
        static readonly ApiGroup api = new ApiGroup("收件箱");
        static readonly GameType Menu = api.Type("Pages.Frame.HomeTop.CfgMenu.Body");
        static readonly GameMember openInbox = Menu.Member("toInboxBtn_");
        static readonly GameType Inbox = api.Type("Common.InboxWin.Body");
        static readonly GameMember amount = Inbox.Member("TotalAmount");
        static readonly GameMember getAll = Inbox.Member("getAllBtn_");

        public override string Id => "inbox";
        public override string Name => "收件箱";
        public override string Desc => "全领，超过上限的留在箱子里";
        public override int Order => 20;
        public override ApiGroup[] Needs => new[] { api };

        public override IEnumerator Run(TaskContext ctx)
        {
            int received = 0, left = 0, before = -1;
            // 一般两遍就够：第一遍领，第二遍确认。上限只是防止死循环
            for (var i = 0; i < 6; i++)
            {
                ctx.Step("打开收件箱");
                yield return Open();
                left = Count();
                if (left == 0 || left == before) break;

                before = left;
                ctx.Step($"领取 {left} 件");
                yield return Ui.Click("全部领取", () => getAll.Get<Component>(Windows.Body(Inbox)), () => Windows.Has(Windows.Dialog));
                yield return Windows.Answer("全部领取", true);
                // 领到了列表会变短（获得一览可能被设置成不弹窗），一件都没领成会弹原因
                yield return Ui.Wait("领取结果", () => GameState.BusyReason == null && (Count() != before || !Inbox.Is(Windows.Top()?.Body)), 60);
                yield return Windows.CloseUntil(Inbox);
                left = Count();
                received += before - left;
                before = left;
                yield return Windows.CloseAll();
                if (left == 0) before = -1;
            }
            yield return Windows.CloseAll();

            if (received > 0) ctx.Finish(left > 0 ? Outcome.Blocked : Outcome.Done, $"领了 {received} 件" + (left > 0 ? $"，还有 {left} 件因为持有上限等原因没收下" : ""));
            else if (left > 0) ctx.Finish(Outcome.Blocked, $"{left} 件都收不下，多半是到了持有上限，请整理后再领");
            else ctx.Finish(Outcome.Nothing, "收件箱是空的");
        }

        static int Count() => amount.Get<int>(Windows.Body(Inbox) ?? throw TaskEnd.Failed("收件箱窗口不见了"));

        static IEnumerator Open()
        {
            yield return Ui.Click("打开菜单", () => Home.Menu("tm_menu"), () => Windows.Has(Menu));
            yield return Ui.Click("打开收件箱", () => openInbox.Get<Component>(Windows.Body(Menu)), () => Windows.Has(Inbox));
            yield return Ui.WaitIdle();
        }
    }
}
