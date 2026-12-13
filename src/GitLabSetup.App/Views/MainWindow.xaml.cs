using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GitLabSetup.App.Services;
using GitLabSetup.App.ViewModels;

namespace GitLabSetup.App.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly StartupOptions _options;
    private readonly ShowcaseDirector _showcase;
    private bool _scrollQueued;

    public MainWindow(MainViewModel viewModel, StartupOptions options, ShowcaseDirector showcase)
    {
        InitializeComponent();

        _viewModel = viewModel;
        _options = options;
        _showcase = showcase;
        DataContext = viewModel;

        // Never larger than the screen it opens on.
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);

        SourceInitialized += (_, _) => WindowChrome.UseDarkTitleBar(this);
        Loaded += OnLoaded;

        viewModel.PropertyChanged += OnViewModelChanged;
        viewModel.LogEntries.CollectionChanged += OnLogChanged;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;

        if (_options.Showcase is { } scene)
        {
            // Example data on screen; nothing runs.
            _showcase.Present(_viewModel, scene);
            return;
        }

        _viewModel.Start();
    }

    /// <summary>A different step starts at its top, not wherever the last one was scrolled to.</summary>
    private void OnStepSelected(object sender, SelectionChangedEventArgs e) => StepScroll.ScrollToTop();

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsLogOpen) && _viewModel.IsLogOpen)
        {
            QueueScrollToLatest();
        }
    }

    private void OnLogChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Add && _viewModel.IsLogOpen)
        {
            QueueScrollToLatest();
        }
    }

    /// <summary>Keeps the newest line in view; a burst of lines causes one scroll, not one each.</summary>
    private void QueueScrollToLatest()
    {
        if (_scrollQueued)
        {
            return;
        }

        _scrollQueued = true;

        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _scrollQueued = false;

            if (LogList.Items.Count > 0)
            {
                LogList.ScrollIntoView(LogList.Items[^1]);
            }
        });
    }
}
