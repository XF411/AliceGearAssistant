using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;

namespace AliceGearAssistant.Launcher
{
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
}
