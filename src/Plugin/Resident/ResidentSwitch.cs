using System.Collections.Generic;

namespace AliceGearAssistant
{
    /// <summary>常驻功能现在怎么样。写进 JSON 时用小写。</summary>
    public enum ResidentState
    {
        /// <summary>关着。</summary>
        Off,
        /// <summary>开着，在等条件。</summary>
        Waiting,
        /// <summary>正在动手。</summary>
        Working,
        /// <summary>被日常或玩家占着，先让开。</summary>
        Paused,
        /// <summary>要人处理，说明里写了原因。</summary>
        Blocked,
    }

    /// <summary>一个随时能开关的常驻功能：开关、状态、给人看的说明。</summary>
    public class ResidentSwitch
    {
        public bool On { get; private set; }
        public ResidentState State { get; private set; }
        public string Detail { get; private set; } = "没有打开";

        public ResidentSwitch(bool on = false) { if (on) Turn(true); }

        /// <summary>没有变化就什么也不做；停在“要人处理”时再开一次，会重新来过。</summary>
        public void Turn(bool on)
        {
            if (on == On && State != ResidentState.Blocked) return;
            On = on;
            Turned();
        }

        protected virtual void Turned()
        {
            if (On) Say(ResidentState.Waiting, "已打开"); else Say(ResidentState.Off, "没有打开");
        }

        protected void Say(ResidentState state, string detail) { State = state; Detail = detail; }

        public Dictionary<string, object> ToJson() => Api.Map("on", On, "state", State.ToString().ToLowerInvariant(), "detail", Detail);
    }
}
