using System.Windows;
using AocControlCenter.App.Services;
using AocControlCenter.App.ViewModels;

namespace AocControlCenter.App;

/// <summary>The shell window. Presentation only: it binds the view model and applies the title-bar theme.</summary>
public partial class MainWindow : Window
{
    /// <summary>Creates the window.</summary>
    public MainWindow(MainViewModel viewModel, IThemeService theme)
    {
        InitializeComponent();
        DataContext = viewModel;
        SourceInitialized += (_, _) => theme.AttachWindow(this);
    }
}
