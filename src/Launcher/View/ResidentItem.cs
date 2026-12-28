using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;

namespace AliceGearAssistant.Launcher
{
    /// <summary>“常驻”页的一行：开关、说明和游戏里现在的状态。</summary>
    public sealed class ResidentItem : Bindable
    {
        readonly ResidentSync sync;
        readonly string icon;
        string state = "", detail = "";
        public string Key { get; }
        public string Name { get; }
        public string Desc { get; }
        public string Glyph { get; }

        public ResidentItem(ResidentSync sync, string key, string icon, string glyph, string name, string desc)
        {
            this.sync = sync;
            this.icon = icon;
            Key = key;
            Glyph = glyph;
            Name = name;
            Desc = desc;
            Art.Now.PropertyChanged += (_, __) => Changed(nameof(Icon));
        }

        public ImageSource Icon => Art.Now[icon];
        public bool On { get => sync.IsOn(Key); set { if (value != On) sync.Switch(Key, value); } }
        public string State { get => state; private set { if (Set(ref state, value)) { Changed(nameof(Label)); Changed(nameof(Fill)); } } }
        public string Detail { get => detail; private set => Set(ref detail, value); }
        public string Label => Marks.OfResident(state).label;
        public Brush Fill => Marks.OfResident(state).fill;

        /// <summary>跟着最近一次看到的游戏更新。</summary>
        public void Update(LinkState link)
        {
            Changed(nameof(On));
            var now = sync.Now(Key);
            if (!On) (State, Detail) = ("off", "");
            else if (link == LinkState.NoGame) (State, Detail) = ("", "游戏启动后生效");
            else if (sync.Problem != null) (State, Detail) = ("blocked", sync.Problem);
            else if (link == LinkState.NoPlugin) (State, Detail) = ("", "插件还没连上，连上后生效");
            else if (link == LinkState.Silent) (State, Detail) = ("", "游戏没有响应");
            else if (now == null) (State, Detail) = ("", "正在告诉游戏");
            else (State, Detail) = (now.State, now.Detail);
        }
    }
}
