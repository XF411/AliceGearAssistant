using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;

namespace AliceGearAssistant
{
    /// <summary>
    /// 战斗里能不能操作、怎么出手。日常里的战斗和常驻的战斗辅助共用。
    /// 用到的对象都是游戏自己记着的，一次场景也不扫，所以每帧看都不卡。
    /// </summary>
    public static class Combat
    {
        public static readonly ApiGroup Api = new ApiGroup("战斗操作");

        static readonly GameType Battle = Api.Type("Battle");
        static readonly GameMember inAction = Battle.Member("IsInAction");
        static readonly GameMember inputOpen = Battle.Member("IsEnablePlayerInput");
        static readonly GameMember inDemo = Battle.Member("IsDemo");
        static readonly GameMember online = Battle.Member("IsOnlineMode");
        static readonly GameMember commander = Battle.Member("IsAutoBattleStyle");
        static readonly GameMember setting = Battle.Member("setting_");
        static readonly GameMember quest = Api.Type("BattleStartSetting").Member("questType");
        static readonly GameType Hud = Api.Type("BattleUI.BattleUICtrl");
        static readonly GameMember hud = Hud.Member("Instance");
        static readonly GameMember skills = Hud.Member("skillButtonList");
        static readonly GameMember icons = Hud.Member("UnitIcons");
        static readonly GameType Skill = Api.Type("BattleUI.UISkillButton");
        static readonly GameMember skillReady = Skill.Member("IsEnableAction");
        static readonly GameMember skillButton = Skill.Member("button_");
        static readonly GameMember supporter = Api.Type("BattleUI.UnitIcons.Manager").Member("Supporter");
        static readonly GameType Support = Api.Type("BattleUI.UnitIcons.BtnReserveSupporter");
        static readonly GameMember call = Support.Member("btn_");
        static readonly GameMember callable = Support.Member("onRoot_");
        static readonly GameType Effects = Api.Type("BattleUI.Fx.BattleFxCtrl");
        static readonly GameMember effects = Effects.Member("Instance");
        static readonly GameType EffectKind = Api.Type("BattleUI.Fx.BattleFxCtrl+FxType");
        static readonly GameMethod effect = Effects.Method("getFxBase", EffectKind.Type);
        static object failed;
        static readonly GameType Time = Api.Type("Common.AppTime");
        static readonly GameMember time = Time.Service();
        static readonly GameMember paused = Time.Member("IsPause");

        public static bool Online => online.Get<bool>(GameState.Battle);
        /// <summary>指挥官模式，或者全队自动的那种。</summary>
        public static bool Commander => commander.Get<bool>(GameState.Battle);
        public static int QuestKind => quest.Get<int>(setting.Get(GameState.Battle));

        static object Shown => hud.Get();

        /// <summary>弹着的失败窗，没弹就是 null。每场只有一个，不用时是藏起来的。</summary>
        public static Component Failed
        {
            get
            {
                var all = effects.Get();
                if (GameMember.Dead(all)) return null;
                var window = effect.Call<Component>(all, failed ?? (failed = Enum.Parse(EffectKind.Type, "Failed")));
                return Ui.Visible(window) ? window : null;
            }
        }

        /// <summary>弹着窗口、失败窗、教学提示或暂停菜单，要停手。后三种不算窗口，但单人战斗里都会让游戏时间停住。</summary>
        public static bool Held => Windows.Any || Failed || (time.Get() is Component t && t && paused.Get<bool>(t));

        /// <summary>轮到玩家操作。战斗刚载入时里面的东西还没建好，读不到就当不能操作。</summary>
        public static bool CanAct
        {
            get
            {
                try { return GameState.Battle is Component b && inAction.Get<bool>(b) && inputOpen.Get<bool>(b) && !inDemo.Get<bool>(b) && !Failed; }
                catch (TargetInvocationException) { return false; }
            }
        }

        /// <summary>每次按下前都要再过一遍，窗口可能就在这几帧里弹出来。</summary>
        static bool Clear => CanAct && !Held;

        /// <summary>出手一轮：连点射击，放一个好了的技能，再横移。single 是单人战斗，多叫一次支援，走得也勤。</summary>
        public static IEnumerator Turn(int turn, bool single = false)
        {
            // 不能出手时也要等一下再回去，否则调用方的循环会在同一帧里空转
            if (!Clear || !(Blank() is Vector2 blank)) { yield return 0.2f; yield break; }
            for (var i = 0; i < (single ? 3 : 6) && Clear && !Ui.TopAt(blank); i++)
            {
                yield return Ui.TapPoint(blank, still: () => Clear);
                yield return 0.1f;
            }
            var ready = ReadySkills();
            if (ready.Count > 0 && Clear) yield return Ui.TapPoint(Center(ready[turn % ready.Count]), 0.08f, () => Clear);
            // 单人补关先使用装备技能，再叫出已选的支援角色。协力不走这个入口。
            if (single && Clear && SupportButton() is Component button)
            {
                yield return Ui.TapPoint(Center(button), 0.1f, () => Clear);
                if (SupportButton() == null) Log.Info("单人支援已响应");
            }
            // 单人连着横移几次再换边，避免立刻折返撞上上一波子弹。
            if ((single || turn % 5 == 0) && Clear && !Ui.TopAt(blank))
            {
                bool right = single ? (turn - 1) / 3 % 2 == 0 : turn % 10 == 0;
                var delta = new Vector2(Screen.width * (right ? 0.09f : -0.09f), Screen.height * (single ? 0.04f : 0.03f));
                yield return Ui.Drag(blank, blank + delta, 0.15f, single ? 0.55f : 0.4f, () => Clear);
            }
        }

        static Vector2 Center(Component button) => Ui.ScreenRect((RectTransform)button.transform).center;

        /// <summary>战场上没有界面盖着的一点。点在界面上不会开火。</summary>
        internal static Vector2? Blank()
        {
            foreach (var p in new[] { (0.6f, 0.55f), (0.5f, 0.6f), (0.4f, 0.55f), (0.5f, 0.45f), (0.7f, 0.6f), (0.3f, 0.6f) })
            {
                var point = new Vector2(Screen.width * p.Item1, Screen.height * p.Item2);
                if (!Ui.TopAt(point)) return point;
            }
            return null;
        }

        static List<Component> ReadySkills() => GameMember.Dead(Shown)
            ? new List<Component>()
            : skills.Get<IEnumerable>(Shown).Cast<object>()
                .Where(s => !GameMember.Dead(s) && skillReady.Get<bool>(s)).Select(s => skillButton.Get<Component>(s)).Where(Ui.Clickable).ToList();

        static Component SupportButton()
        {
            var panel = GameMember.Dead(Shown) ? null : supporter.Get<Component>(icons.Get(Shown));
            if (!Ui.Visible(panel) || !callable.Get<GameObject>(panel).activeInHierarchy) return null;
            var button = call.Get<Component>(panel);
            return Ui.Clickable(button) ? button : null;
        }
    }
}
