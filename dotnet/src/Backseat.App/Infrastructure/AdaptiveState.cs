namespace Backseat.App.Infrastructure;

public enum AdaptiveState
{
    Wide,
    Medium,
    Narrow,
    Compact,
}

public static class AdaptiveStateHelper
{
    public const double WideMinWidth = 1100;
    public const double MediumMinWidth = 880;
    public const double NarrowMinWidth = 700;

    public static AdaptiveState FromWidth(double width)
    {
        if (width >= WideMinWidth)
        {
            return AdaptiveState.Wide;
        }

        if (width >= MediumMinWidth)
        {
            return AdaptiveState.Medium;
        }

        if (width >= NarrowMinWidth)
        {
            return AdaptiveState.Narrow;
        }

        return AdaptiveState.Compact;
    }
}
