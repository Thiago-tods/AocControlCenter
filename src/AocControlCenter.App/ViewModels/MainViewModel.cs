using AocControlCenter.App.Localization;
using AocControlCenter.App.Mvvm;
using AocControlCenter.App.Services;

namespace AocControlCenter.App.ViewModels;

/// <summary>Shell: navigation between pages and a banner for connection problems.</summary>
public sealed class MainViewModel : ObservableObject
{
    private readonly IMonitorSession _session;
    private readonly ILocalizer _loc;
    private PageViewModel _selectedPage;

    /// <summary>Creates the shell. <paramref name="pages"/> is shown in this order; the first is selected.</summary>
    public MainViewModel(IReadOnlyList<PageViewModel> pages, IMonitorSession session, ILocalizer loc, MonitorSelectorViewModel monitors)
    {
        if (pages.Count == 0) throw new ArgumentException("At least one page is required.", nameof(pages));
        Pages = pages;
        Monitors = monitors;
        _selectedPage = pages[0];
        _session = session;
        _loc = loc;
        session.StateChanged += (_, _) => { OnPropertyChanged(nameof(ShowBanner)); OnPropertyChanged(nameof(BannerText)); OnPropertyChanged(nameof(BannerTone)); };
        loc.CultureChanged += (_, _) => OnPropertyChanged(string.Empty);
    }

    /// <summary>The monitor selector shown above the navigation.</summary>
    public MonitorSelectorViewModel Monitors { get; }

    /// <summary>The Display page, whose pending change drives the confirmation overlay.</summary>
    public DisplayViewModel? DisplayPage => Pages.OfType<DisplayViewModel>().FirstOrDefault();

    /// <summary>Navigation pages.</summary>
    public IReadOnlyList<PageViewModel> Pages { get; }

    /// <summary>The visible page.</summary>
    public PageViewModel SelectedPage { get => _selectedPage; set => SetField(ref _selectedPage, value ?? _selectedPage); }

    /// <summary>Application name.</summary>
    public string AppName => _loc["App.Name"];

    /// <summary>True when the monitor is not usable.</summary>
    public bool ShowBanner => _session.State.Status != ConnectionStatus.Connected;

    /// <summary>Banner message.</summary>
    public string BannerText => _loc[_session.State.MessageKey];

    /// <summary>Banner tone.</summary>
    public Tone BannerTone => _session.State.Status == ConnectionStatus.Detecting ? Tone.Neutral : Tone.Warning;
}
