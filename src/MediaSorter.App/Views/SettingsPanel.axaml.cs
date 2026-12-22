using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;

namespace MediaSorter.App.Views;

public partial class SettingsPanel : UserControl
{
    public SettingsPanel() => AvaloniaXamlLoader.Load(this);

    private void OnBackdropPressed(object? sender, PointerPressedEventArgs e) => (DataContext as MainViewModel)?.CloseSettingsCommand.Execute(null);
}
