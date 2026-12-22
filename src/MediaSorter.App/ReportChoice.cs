using CommunityToolkit.Mvvm.ComponentModel;
using MediaSorter.Core.Skips;

namespace MediaSorter.App;

public sealed partial class ReportChoice : ObservableObject
{
    [ObservableProperty] private bool _offersReports = ReportSettings.Load().OffersReports;

    partial void OnOffersReportsChanged(bool value) => new ReportSettings(value).Save();
}
