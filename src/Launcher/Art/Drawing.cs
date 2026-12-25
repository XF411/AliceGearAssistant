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

    /// <summary>切掉几个角的框。游戏里每个形状只切一两个角，其余是小圆角。</summary>
    public sealed class CutBox : Decorator
    {
        public static readonly DependencyProperty FillProperty = Reg(nameof(Fill), typeof(Brush), null), StrokeProperty = Reg(nameof(Stroke), typeof(Brush), null), TopLineProperty = Reg(nameof(TopLine), typeof(Brush), null),
            ThicknessProperty = Reg(nameof(Thickness), typeof(double), 0.0), CutProperty = Reg(nameof(Cut), typeof(CornerRadius), new CornerRadius()), PaddingProperty = Reg(nameof(Padding), typeof(Thickness), new Thickness());

        static DependencyProperty Reg(string name, Type type, object value) =>
            DependencyProperty.Register(name, type, typeof(CutBox), new FrameworkPropertyMetadata(value, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.AffectsMeasure));

        public Brush Fill { get => (Brush)GetValue(FillProperty); set => SetValue(FillProperty, value); }
        public Brush Stroke { get => (Brush)GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }
        /// <summary>顶上那条细线。</summary>
        public Brush TopLine { get => (Brush)GetValue(TopLineProperty); set => SetValue(TopLineProperty, value); }
        public double Thickness { get => (double)GetValue(ThicknessProperty); set => SetValue(ThicknessProperty, value); }
        /// <summary>四个角各切多少，0 是不切。</summary>
        public CornerRadius Cut { get => (CornerRadius)GetValue(CutProperty); set => SetValue(CutProperty, value); }
        public Thickness Padding { get => (Thickness)GetValue(PaddingProperty); set => SetValue(PaddingProperty, value); }

        protected override Size MeasureOverride(Size space)
        {
            double w = Padding.Left + Padding.Right, h = Padding.Top + Padding.Bottom;
            if (Child == null) return new Size(w, h);
            Child.Measure(new Size(Math.Max(0, space.Width - w), Math.Max(0, space.Height - h)));
            return new Size(Child.DesiredSize.Width + w, Child.DesiredSize.Height + h);
        }

        protected override Size ArrangeOverride(Size size)
        {
            Child?.Arrange(new Rect(Padding.Left, Padding.Top, Math.Max(0, size.Width - Padding.Left - Padding.Right), Math.Max(0, size.Height - Padding.Top - Padding.Bottom)));
            return size;
        }

        protected override void OnRender(DrawingContext d)
        {
            var t = Thickness / 2;
            double l = t, top = t, r = ActualWidth - t, b = ActualHeight - t;
            if (r <= l || b <= top) return;
            var shape = new StreamGeometry();
            using (var g = shape.Open())
            {
                g.BeginFigure(new Point(l + Cut.TopLeft, top), true, true);
                g.PolyLineTo(new[]
                {
                    new Point(r - Cut.TopRight, top), new Point(r, top + Cut.TopRight), new Point(r, b - Cut.BottomRight), new Point(r - Cut.BottomRight, b),
                    new Point(l + Cut.BottomLeft, b), new Point(l, b - Cut.BottomLeft), new Point(l, top + Cut.TopLeft),
                }, true, false);
            }
            shape.Freeze();
            d.DrawGeometry(Fill, Stroke == null || Thickness <= 0 ? null : new Pen(Stroke, Thickness), shape);
            if (TopLine != null) d.DrawRectangle(TopLine, null, new Rect(l + Cut.TopLeft, top, Math.Max(0, r - l - Cut.TopLeft - Cut.TopRight), 2));
        }
    }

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
