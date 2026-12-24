using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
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

    /// <summary>颜色。每种状态都另有文字，不只靠颜色区分。</summary>
    static class Tones
    {
        public static readonly Brush Good = Solid("#1F7A4A"), Busy = Solid("#2C66C9"), Warn = Solid("#A35F00"), Bad = Solid("#B83232"), Quiet = Solid("#5E6B79"), Off = Solid("#A9B3BE");
        public static readonly Brush GoodFill = Solid("#E3F3EA"), BusyFill = Solid("#E2ECFB"), WarnFill = Solid("#FDEFD6"), BadFill = Solid("#FBE4E4"), QuietFill = Solid("#EDF0F3");

        static Brush Solid(string color)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
            b.Freeze();
            return b;
        }

        /// <summary>状态的中文、字色、底色。</summary>
        public static (string label, Brush tone, Brush fill) Of(string status)
        {
            switch (status)
            {
                case "running": return ("进行中", Busy, BusyFill);
                case "waiting": return ("等待", Quiet, QuietFill);
                case "done": return ("完成", Good, GoodFill);
                case "nothing": return ("没有可做", Good, GoodFill);
                case "locked": return ("未解锁", Quiet, QuietFill);
                case "maintenance": return ("维护中", Warn, WarnFill);
                case "skipped": return ("没执行", Quiet, QuietFill);
                case "blocked": return ("要你处理", Warn, WarnFill);
                case "failed": return ("失败", Bad, BadFill);
                default: return (status, Quiet, QuietFill);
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
        }

        public string Name => Info.Name;
        public string Desc => Info.Desc;
        public bool HasDesc => Desc.Length > 0;
        public string Tip => HasDesc ? Desc : null;

        public bool On
        {
            get => settings.IsOn(Info);
            set { settings.Tasks[Info.Id] = value; Changed(); changed(); }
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
        }

        public bool On
        {
            get => settings.Option(task, key) as bool? ?? fallback;
            set { settings.SetOption(task, key, value); Changed(); changed(); }
        }
    }

    /// <summary>“本轮”里的一行。</summary>
    public sealed class StepItem : Bindable
    {
        string name, status, detail, took;

        public string Name { get => name; set => Set(ref name, value); }
        public string Detail { get => detail; set => Set(ref detail, value); }
        public string Took { get => took; set => Set(ref took, value); }
        public string Status
        {
            get => status;
            set
            {
                if (!Set(ref status, value)) return;
                Changed(nameof(Label));
                Changed(nameof(Tone));
                Changed(nameof(Fill));
                Changed(nameof(Weight));
            }
        }

        public string Label => Tones.Of(status).label;
        public Brush Tone => Tones.Of(status).tone;
        public Brush Fill => Tones.Of(status).fill;
        public FontWeight Weight => status == "running" ? FontWeights.SemiBold : FontWeights.Normal;
    }
}
