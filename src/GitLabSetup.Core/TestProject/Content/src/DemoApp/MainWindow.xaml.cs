using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using Demo.Greeter;

namespace Demo.App;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();

        var version = typeof(MainWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0];

        SourceText.Text = Greeting.Source;
        VersionText.Text = "The application is version " + (version ?? "unknown") + ".";
        NameBox.Text = Environment.UserName;
        NameBox.Focus();
    }

    private void OnNameChanged(object sender, TextChangedEventArgs e) =>
        GreetingText.Text = Greeting.For(NameBox.Text);
}
