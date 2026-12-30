namespace FileMind.Core;

public static class PanelLayout
{
    public static double Width(double availableDip) => Math.Clamp(availableDip, 0, 520);
}
