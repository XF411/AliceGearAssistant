using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace AliceGearAssistant.Launcher
{
    /// <summary>描边字和宽字距小字。游戏里彩色按钮上的白字都有深色描边，标题旁边都有一行拉开字距的英文。</summary>
    public sealed class ArtText : FrameworkElement
    {
        public static readonly DependencyProperty TextProperty = Reg(nameof(Text), typeof(string), ""), FillProperty = Reg(nameof(Fill), typeof(Brush), Brushes.White), StrokeProperty = Reg(nameof(Stroke), typeof(Brush), null),
            StrokeWidthProperty = Reg(nameof(StrokeWidth), typeof(double), 0.0), SpacingProperty = Reg(nameof(Spacing), typeof(double), 0.0);

        static DependencyProperty Reg(string name, Type type, object value) =>
            DependencyProperty.Register(name, type, typeof(ArtText), new FrameworkPropertyMetadata(value, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.AffectsMeasure, (o, _) => ((ArtText)o).shape = null));

        public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
        public Brush Fill { get => (Brush)GetValue(FillProperty); set => SetValue(FillProperty, value); }
        public Brush Stroke { get => (Brush)GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }
        public double StrokeWidth { get => (double)GetValue(StrokeWidthProperty); set => SetValue(StrokeWidthProperty, value); }
        /// <summary>每个字后面多空多少。</summary>
        public double Spacing { get => (double)GetValue(SpacingProperty); set => SetValue(SpacingProperty, value); }

        Geometry shape;
        Size size;

        protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
        {
            base.OnPropertyChanged(e);
            // 字体、字号、粗细是继承来的
            if (e.Property == TextBlock.FontFamilyProperty || e.Property == TextBlock.FontSizeProperty || e.Property == TextBlock.FontWeightProperty) { shape = null; InvalidateMeasure(); InvalidateVisual(); }
        }

        void Build()
        {
            if (shape != null) return;
            var face = new Typeface(TextBlock.GetFontFamily(this), FontStyles.Normal, TextBlock.GetFontWeight(this), FontStretches.Normal);
            FormattedText Format(string s) => new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, TextBlock.GetFontSize(this), Brushes.White, 1);
            var text = Text ?? "";
            if (Spacing == 0)
            {
                var all = Format(text);
                shape = all.BuildGeometry(new Point());
                size = new Size(all.WidthIncludingTrailingWhitespace, all.Height);
            }
            else
            {
                var group = new GeometryGroup { FillRule = FillRule.Nonzero };
                double x = 0, h = Format(" ").Height;
                foreach (var c in text)
                {
                    var one = Format(c.ToString());
                    group.Children.Add(one.BuildGeometry(new Point(x, 0)));
                    x += one.WidthIncludingTrailingWhitespace + Spacing;
                }
                shape = group;
                size = new Size(Math.Max(0, x - Spacing), h);
            }
            shape.Freeze();
        }

        protected override Size MeasureOverride(Size space)
        {
            Build();
            return new Size(Math.Min(size.Width, space.Width), Math.Min(size.Height, space.Height));
        }

        protected override void OnRender(DrawingContext d)
        {
            Build();
            if (Stroke != null && StrokeWidth > 0) d.DrawGeometry(null, new Pen(Stroke, StrokeWidth) { LineJoin = PenLineJoin.Round }, shape);
            d.DrawGeometry(Fill, null, shape);
        }
    }
}
