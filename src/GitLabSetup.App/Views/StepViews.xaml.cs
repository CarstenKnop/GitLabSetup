using System.Windows;

namespace GitLabSetup.App.Views;

/// <summary>
/// The step templates. There is no code here on purpose: no step of this application takes
/// a secret from the person, so everything on screen is plain data binding.
/// </summary>
internal sealed partial class StepViews : ResourceDictionary
{
    public StepViews() => InitializeComponent();
}
