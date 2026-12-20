using System.Windows.Input;

namespace TMan.Views;

public static class AppCommands
{
    public static readonly RoutedUICommand Find = new("Пошук", nameof(Find), typeof(AppCommands));
    public static readonly RoutedUICommand Refresh = new("Оновити", nameof(Refresh), typeof(AppCommands));
}
