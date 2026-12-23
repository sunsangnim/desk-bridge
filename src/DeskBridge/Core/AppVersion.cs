namespace DeskBridge.Core;

public static class AppVersion
{
    public static string Text { get; } = typeof(AppVersion).Assembly.GetName().Version!.ToString(3);
}
