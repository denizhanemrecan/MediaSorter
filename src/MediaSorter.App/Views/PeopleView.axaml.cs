using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.VisualTree;

namespace MediaSorter.App.Views;

public partial class PeopleView : UserControl
{
    public PeopleView()
    {
        AvaloniaXamlLoader.Load(this);
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(LostFocusEvent, OnLostFocus, RoutingStrategies.Bubble);
    }

    private static void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
            CommitName(e.Source);
    }

    private static void OnLostFocus(object? sender, RoutedEventArgs e) => CommitName(e.Source);

    private static void CommitName(object? source)
    {
        if ((source as Control)?.FindAncestorOfType<AutoCompleteBox>(includeSelf: true) is { DataContext: PersonView person, IsDropDownOpen: false })
            person.CommitName();
    }
}
