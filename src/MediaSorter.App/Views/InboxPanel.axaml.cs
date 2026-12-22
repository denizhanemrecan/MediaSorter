using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;

namespace MediaSorter.App.Views;

public partial class InboxPanel : UserControl
{
    public InboxPanel() => AvaloniaXamlLoader.Load(this);

    private void OnBackdropPressed(object? sender, PointerPressedEventArgs e) => (DataContext as InboxViewModel)?.CloseCommand.Execute(null);
}
