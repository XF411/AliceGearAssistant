using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;

namespace AliceGearAssistant.Launcher
{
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
}
