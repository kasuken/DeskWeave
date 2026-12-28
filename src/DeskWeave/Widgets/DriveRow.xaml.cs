using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DeskWeave.Core;
using DeskWeave.Services;

namespace DeskWeave.Widgets;

/// <summary>One drive in the system panel: free space, a usage bar and, for the Windows drive, read and write rates.</summary>
internal partial class DriveRow : UserControl
{
    public DriveRow() => InitializeComponent();

    public void Update(DiskSample drive, Brush tint)
    {
        DriveName.Text = drive.Path;
        Detail.Text = $"{Formatting.Bytes(drive.Available)} free of {Formatting.Bytes(drive.Total)}";
        Percent.Text = Formatting.Percent(drive.Percent);
        Usage.Value = drive.Percent;
        Usage.Foreground = tint;
        Io.Text = drive.IsSystem ? $"R {Formatting.Rate(drive.ReadRate)}   W {Formatting.Rate(drive.WriteRate)}" : string.Empty;
        Io.Visibility = drive.IsSystem ? Visibility.Visible : Visibility.Collapsed;
    }
}