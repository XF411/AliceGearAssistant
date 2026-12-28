using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;

namespace AliceGearAssistant.Launcher
{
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
