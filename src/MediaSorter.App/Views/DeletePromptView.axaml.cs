using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;

namespace MediaSorter.App.Views;

public partial class DeletePromptView : UserControl
{
    public DeletePromptView() => AvaloniaXamlLoader.Load(this);

    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        this.GetControl<Button>("CancelButton").Focus();
    }
}
