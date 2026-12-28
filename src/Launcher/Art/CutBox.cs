using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace AliceGearAssistant.Launcher
{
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
}
