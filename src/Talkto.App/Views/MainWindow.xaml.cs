using Microsoft.UI.Xaml;
using Talkto.App.Services;

namespace Talkto.App.Views;

internal sealed partial class MainWindow : Window
{
    public MainWindow(AppHost host) => InitializeComponent();
    public void NavigateTo(MainPage page) { }
}
