using System;
using UnityEngine;

namespace AliceGearAssistant
{
    /// <summary>只辅助玩家自己选中的单人战斗。每场重新开启，不选关、不点结算和重试。</summary>
    public sealed class ManualCombat
    {
        static readonly ApiGroup api = new ApiGroup("手选单人战斗");
        static readonly GameType Battle = api.Type("Battle");
        static readonly GameMember online = Battle.Member("IsOnlineMode");
        static readonly GameMember auto = Battle.Member("IsAutoBattleStyle");
        static readonly GameMember setting = Battle.Member("setting_");
        static readonly GameMember quest = api.Type("BattleStartSetting").Member("questType");
        static readonly GameType Failed = api.Type("BattleUI.Fx.BattleFailed");
        public static bool Ready => api.Ok;
        Component battle;
        Flow flow;
        int turn;
        bool active;
        double notice;
        string message;

        public static bool Allowed(int type, bool multiplayer, bool commander) =>
            !multiplayer && !commander && (type == 110 || type == 120 || type == 140 || type == 150 || type == 160 || type == 180);

        public void Tick(bool busy)
        {
            if (busy) { if (active) Stop(); return; }
            bool focused = Application.isFocused;
            bool toggle = focused && (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl)) && Input.GetKeyDown(KeyCode.F8);
            if (!active && !toggle) return;
            try
            {
                if (active && (toggle || (focused && (Input.GetMouseButtonDown(0) || Input.GetMouseButtonDown(1)))))
                {
                    Stop();
                    return;
                }
                if (!active) battle = Ui.Find(Battle);
                if (!battle || !Ui.Visible(battle) || Ui.Find(Failed) || Quest.OnResult || Windows.Top() != null
                    || !Allowed(quest.Get<int>(setting.Get(battle)), online.Get<bool>(battle), auto.Get<bool>(battle)))
                {
                    if (active) Stop();
                    else Show("AUTO unavailable");
                    return;
                }
                if (!active)
                {
                    active = true;
                    turn = 0;
                    Show("AUTO ON  |  Ctrl+F8 OFF");
                }
                if (!StoryTask.CanAct) { Release(); return; }
                if (flow == null || flow.Done) flow = new Flow(StoryTask.CombatTurn(++turn, single: true));
                flow.Tick(Clock.Now);
            }
            catch (Exception e)
            {
                Stop();
                Log.Warn("战斗辅助停止：" + e.Message);
            }
        }

        void Release()
        {
            flow?.Dispose();
            flow = null;
            VirtualPointer.Off();
        }

        public void Stop()
        {
            active = false;
            battle = null;
            Release();
            Show("AUTO OFF");
        }

        void Show(string text)
        {
            notice = Clock.Now + 2;
            message = text;
            Log.Info("单人战斗辅助 " + text);
        }

        public void Draw()
        {
            if (active || Clock.Now < notice) GUI.Box(new Rect(8, 32, 176, 26), message);
        }
    }
}
