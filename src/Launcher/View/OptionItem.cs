using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;

namespace AliceGearAssistant.Launcher
{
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
}
