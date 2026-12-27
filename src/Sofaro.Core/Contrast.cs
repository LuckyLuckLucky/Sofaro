namespace Sofaro.Core;

// How well two colours can be told apart, from 1 to 21, as WCAG 2.2 calculates it. Parts of a colour go from 0 to 1.
public static class Contrast
{
    public static double Ratio((double Red, double Green, double Blue) one, (double Red, double Green, double Blue) other)
    {
        var (a, b) = (Light(one), Light(other));
        return (Math.Max(a, b) + .05) / (Math.Min(a, b) + .05);
    }

    // What is seen when a colour lies over another one and lets some of it through.
    public static (double Red, double Green, double Blue) Over((double Red, double Green, double Blue) top, double alpha, (double Red, double Green, double Blue) under) =>
        (top.Red * alpha + under.Red * (1 - alpha), top.Green * alpha + under.Green * (1 - alpha), top.Blue * alpha + under.Blue * (1 - alpha));

    private static double Light((double Red, double Green, double Blue) colour) => .2126 * Linear(colour.Red) + .7152 * Linear(colour.Green) + .0722 * Linear(colour.Blue);
    private static double Linear(double part) => part <= .04045 ? part / 12.92 : Math.Pow((part + .055) / 1.055, 2.4);
}
