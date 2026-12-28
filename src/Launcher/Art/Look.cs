using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace AliceGearAssistant.Launcher
{
    /// <summary>样式里要用、控件本身没有的属性。</summary>
    public static class Look
    {
        /// <summary>读不到官方图标时显示的图标字体字符。</summary>
        public static readonly DependencyProperty GlyphProperty = DependencyProperty.RegisterAttached("Glyph", typeof(string), typeof(Look));
        public static string GetGlyph(DependencyObject o) => (string)o.GetValue(GlyphProperty);
        public static void SetGlyph(DependencyObject o, string value) => o.SetValue(GlyphProperty, value);
    }
}
