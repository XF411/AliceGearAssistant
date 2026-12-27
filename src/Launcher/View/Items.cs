using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;

namespace AliceGearAssistant.Launcher
{
    public abstract class Bindable : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        protected void Changed([CallerMemberName] string name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

        protected bool Set<T>(ref T field, T value, [CallerMemberName] string name = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value;
            Changed(name);
            return true;
        }
    }

    /// <summary>“本轮”里每种状态的小标签和底色。标签照游戏的写法用英文，鼠标停上去有中文。</summary>
    static class Marks
    {
        static readonly Brush Good = Solid("#0A8F6A"), Quiet = Solid("#7F858C"), Warn = Solid("#B85F00"), Bad = Solid("#D8142F"), Busy = new LinearGradientBrush(Color.FromRgb(0, 0x8E, 0xEA), Color.FromRgb(0, 0xB4, 0xF5), 0);

        static Brush Solid(string color)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
            b.Freeze();
            return b;
        }

        public static (string label, string tag, Brush fill) Of(string status)
        {
            switch (status)
            {
                case "running": return ("进行中", "NOW", Busy);
                case "waiting": return ("等待", "WAIT", Quiet);
                case "done": return ("完成", "CLEAR", Good);
                case "nothing": return ("没有可做", "CLEAR", Good);
                case "locked": return ("未解锁", "LOCK", Quiet);
                case "maintenance": return ("维护中", "MAINTE", Warn);
                case "skipped": return ("没执行", "SKIP", Quiet);
                case "blocked": return ("要你处理", "CHECK", Warn);
                case "failed": return ("失败", "FAILED", Bad);
                default: return (status, status.ToUpperInvariant(), Quiet);
            }
        }

        /// <summary>“常驻”页里每种状态的说法和底色。</summary>
        public static (string label, Brush fill) OfResident(string state)
        {
            switch (state)
            {
                case "off": return ("已关闭", Quiet);
                case "waiting": return ("等待中", Good);
                case "working": return ("进行中", Busy);
                case "paused": return ("先让开", Quiet);
                case "blocked": return ("要你处理", Warn);
                default: return ("已打开", Quiet);
            }
        }
    }

    /// <summary>任务清单里的一项。</summary>
    public sealed class TaskItem : Bindable
    {
        readonly Settings settings;
        readonly Action changed;
        public TaskInfo Info { get; }

        public TaskItem(TaskInfo info, Settings settings, Action changed)
        {
            Info = info;
            this.settings = settings;
            this.changed = changed;
            Art.Now.PropertyChanged += (_, __) => Changed(nameof(Icon));
        }

        /// <summary>读不到官方图标时，用系统图标字体里的一个符号代替。</summary>
        static readonly Dictionary<string, string> glyphs = new Dictionary<string, string>
        {
            ["enter"] = "\uE80F", ["inbox"] = "\uE7B8", ["mission_claim"] = "\uE9D5", ["beginner_claim"] = "\uE82D", ["free_gacha"] = "\uE8FA",
            ["gear_shop_free"] = "\uE7BF", ["private_multi"] = "\uE716", ["analyze"] = "\uE721", ["auto_battle"] = "\uE945", ["verify"] = "\uE73A", ["story"] = "\uE82D",
        };

        bool running;
        public ImageSource Icon => Art.Now[(On ? "" : "gray_") + Info.Id];
        public string Glyph => glyphs.TryGetValue(Info.Id, out var g) ? g : "\uE7C1";
        /// <summary>正在跑的就是这一项，卡片亮起来。</summary>
        public bool Running { get => running; set => Set(ref running, value); }

        public string Name => Info.Name;
        public string Desc => Info.Desc;
        public bool HasDesc => Desc.Length > 0;
        public string Tip => HasDesc ? Desc : null;

        public bool On
        {
            get => settings.IsOn(Info);
            set { settings.Tasks[Info.Id] = value; Changed(); Changed(nameof(Icon)); changed(); }
        }
    }

    /// <summary>设置页里一个能开关的任务选项。</summary>
    public sealed class OptionItem : Bindable
    {
        readonly Settings settings;
        readonly Action changed;
        readonly string task, key;
        readonly bool fallback;
        public string Label { get; }
        public string Hint { get; }

        public OptionItem(Settings settings, Action changed, string task, string key, bool fallback, string label, string hint)
        {
            this.settings = settings;
            this.changed = changed;
            this.task = task;
            this.key = key;
            this.fallback = fallback;
            Label = label;
            Hint = hint;
            Art.Now.PropertyChanged += (_, __) => Changed(nameof(Icon));
        }

        public ImageSource Icon => Art.Now[task];

        public bool On
        {
            get => settings.Option(task, key) as bool? ?? fallback;
            set { settings.SetOption(task, key, value); Changed(); changed(); }
        }
    }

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

    /// <summary>“本轮”里的一行。</summary>
    public sealed class StepItem : Bindable
    {
        string name, status, detail, took;

        public string Name { get => name; set { if (Set(ref name, value)) Changed(nameof(Spoken)); } }
        /// <summary>给读屏软件的：状态加任务名。</summary>
        public string Spoken => Label + "：" + Name;
        public string Detail { get => detail; set => Set(ref detail, value); }
        public string Took { get => took; set => Set(ref took, value); }
        public string Status
        {
            get => status;
            set
            {
                if (!Set(ref status, value)) return;
                Changed(nameof(Label));
                Changed(nameof(Spoken));
                Changed(nameof(Tag));
                Changed(nameof(Fill));
            }
        }

        public string Label => Marks.Of(status).label;
        public string Tag => Marks.Of(status).tag;
        public Brush Fill => Marks.Of(status).fill;
    }

    /// <summary>可以选的看板角色。</summary>
    public sealed class CharacterItem : Bindable
    {
        public CharacterItem(int number)
        {
            Number = number;
            Art.Now.PropertyChanged += (_, __) => Changed(nameof(Image));
        }

        bool on;
        public int Number { get; }
        public string Name => "看板角色 " + Number;
        public ImageSource Image => Art.Now["chr" + Number];
        public bool On { get => on; set => Set(ref on, value); }
    }
}
