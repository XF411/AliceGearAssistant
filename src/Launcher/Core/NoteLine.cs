using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace AliceGearAssistant.Launcher
{
    /// <summary>修改内容里的一行，全是普通文字。</summary>
    public sealed class NoteLine
    {
        public string Text { get; set; }
        /// <summary>行首的“・”或序号，不是列表就是空的。</summary>
        public string Mark { get; set; } = "";
        public bool Title { get; set; }
        /// <summary>和上一行之间空开一点。</summary>
        public bool Gap { get; set; }
        /// <summary>左边缩进多少。</summary>
        public double Indent { get; set; }
        public override string ToString() => Mark + Text;
    }
}
