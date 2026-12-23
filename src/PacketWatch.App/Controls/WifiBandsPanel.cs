using Avalonia;
using Avalonia.Controls;

namespace PacketWatch.App.Controls;

/// <summary>Bandes Wi-Fi côte à côte, la première (2,4 GHz, moins de canaux) plus étroite ; l'une sous l'autre dans une fenêtre étroite.</summary>
public sealed class WifiBandsPanel : Panel
{
    private const double RowMinWidth = 900, Gap = 28, StackGap = 14, FirstWeight = 0.77;

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? RowMinWidth : availableSize.Width;
        double height = 0;
        for (var i = 0; i < Children.Count; i++)
        {
            Children[i].Measure(new Size(ChildWidth(i, width), double.PositiveInfinity));
            height = width >= RowMinWidth ? Math.Max(height, Children[i].DesiredSize.Height) : height + Children[i].DesiredSize.Height + (i > 0 ? StackGap : 0);
        }

        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double x = 0, y = 0;
        for (var i = 0; i < Children.Count; i++)
        {
            var size = new Size(ChildWidth(i, finalSize.Width), Children[i].DesiredSize.Height);
            Children[i].Arrange(new Rect(new Point(x, y), size));
            if (finalSize.Width >= RowMinWidth) x += size.Width + Gap;
            else y += size.Height + StackGap;
        }

        return finalSize;
    }

    private double ChildWidth(int index, double total) =>
        total < RowMinWidth || Children.Count < 2 ? total
            : (total - Gap * (Children.Count - 1)) * (index == 0 ? FirstWeight : 1) / (Children.Count - 1 + FirstWeight);
}
