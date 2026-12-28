using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;

namespace AliceGearAssistant.Launcher
{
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
}
