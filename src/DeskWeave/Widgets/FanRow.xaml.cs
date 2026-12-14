using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using DeskWeave.Services;

namespace DeskWeave.Widgets;

internal partial class FanRow : UserControl
{
    private static readonly DependencyProperty MotionEnabledProperty = DependencyProperty.Register(
        "MotionEnabled", typeof(bool), typeof(FanRow),
        new PropertyMetadata(false, (row, _) => ((FanRow)row).UpdateRotation()));
    private bool _running;

    public FanRow()
    {
        InitializeComponent();
        SetResourceReference(MotionEnabledProperty, SystemParameters.ClientAreaAnimationKey);
        IsVisibleChanged += (_, _) => UpdateRotation();
    }

    public void Update(FanSample fan)
    {
        FanName.Text = fan.Name;
        Speed.Text = $"{fan.Rpm:0} RPM";
        _running = fan.Rpm > 0;
        Rotor.Fill = (Brush)FindResource(_running ? "AccentBrush" : "MutedBrush");
        UpdateRotation();
    }

    private void UpdateRotation()
    {
        var spin = _running && IsVisible && (bool)GetValue(MotionEnabledProperty);
        if (spin != Rotation.HasAnimatedProperties)
            Rotation.BeginAnimation(RotateTransform.AngleProperty, spin ? (DoubleAnimation)Resources["Spin"] : null);
    }
}
