using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace MpcOrderManager.Views;

/// <summary>Sizes each child to its content and wraps it onto the next line when needed.</summary>
public sealed class WrapPanel : Panel
{
    public double HorizontalSpacing { get; set; } = 4;
    public double VerticalSpacing { get; set; } = 4;

    protected override Size MeasureOverride(Size availableSize)
    {
        var maximumWidth = 0d;
        var lineWidth = 0d;
        var lineHeight = 0d;
        var totalHeight = 0d;
        var canWrap = !double.IsInfinity(availableSize.Width);

        foreach (var child in Children)
        {
            child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var childSize = child.DesiredSize;
            var requiredWidth = lineWidth == 0 ? childSize.Width : lineWidth + HorizontalSpacing + childSize.Width;

            if (canWrap && lineWidth > 0 && requiredWidth > availableSize.Width)
            {
                maximumWidth = Math.Max(maximumWidth, lineWidth);
                totalHeight += lineHeight + VerticalSpacing;
                lineWidth = childSize.Width;
                lineHeight = childSize.Height;
            }
            else
            {
                lineWidth = requiredWidth;
                lineHeight = Math.Max(lineHeight, childSize.Height);
            }
        }

        maximumWidth = Math.Max(maximumWidth, lineWidth);
        totalHeight += lineHeight;
        return new Size(maximumWidth, totalHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var x = 0d;
        var y = 0d;
        var lineHeight = 0d;

        foreach (var child in Children)
        {
            var childSize = child.DesiredSize;
            var requiredWidth = x == 0 ? childSize.Width : x + HorizontalSpacing + childSize.Width;

            if (x > 0 && requiredWidth > finalSize.Width)
            {
                x = 0;
                y += lineHeight + VerticalSpacing;
                lineHeight = 0;
            }

            child.Arrange(new Rect(x, y, childSize.Width, childSize.Height));
            x += (x == 0 ? 0 : HorizontalSpacing) + childSize.Width;
            lineHeight = Math.Max(lineHeight, childSize.Height);
        }

        return finalSize;
    }
}
