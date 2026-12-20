using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;
using AudioTunePro.App.Views;

namespace AudioTunePro.App.UiTests;

/// <summary>
/// The 3D surround knobs and speaker layout sheet, the Dolby note and the per-app volume popover, rendered offscreen
/// from the real XAML with stand-in view models. Each test also saves a picture under <see cref="MainWindowHarness.SnapshotDirectory"/>.
/// </summary>
[Collection(WpfCollection.Name)]
public sealed class SurroundAndMixerTests
{
    private const double Tolerance = 0.5;
    private readonly WpfFixture _wpf;

    public SurroundAndMixerTests(WpfFixture wpf) => _wpf = wpf;

    [Theory]
    [InlineData(MainWindowHarness.DefaultWidth, MainWindowHarness.DefaultHeight)]
    [InlineData(MainWindowHarness.MinimumWidth, MainWindowHarness.MinimumHeight)]
    public void The_speaker_layout_sheet_fits_the_window_and_renders_without_binding_errors(double width, double height)
    {
        var errors = _wpf.Run(() => MainWindowHarness.CaptureBindingErrors(() =>
        {
            var vm = new FakeMainViewModel(15) { SurroundActive = true, SurroundAmountEnabled = true, IsSpeakerLayoutOpen = true };
            var window = MainWindowHarness.Open(vm, width, height);
            try
            {
                MainWindowHarness.Snapshot(window, $"speaker_layout_{width:0}x{height:0}", width, height);
                var sheet = MainWindowHarness.Descendants<Grid>(MainWindowHarness.Root(window)).Single(g => g.Name == "SpeakerLayoutSheet");
                var panel = MainWindowHarness.Descendants<Border>(sheet).First();
                var bounds = MainWindowHarness.Bounds(panel, window);
                Assert.True(bounds.Left >= -Tolerance && bounds.Right <= width + Tolerance, $"sheet is {bounds} in a {width} wide window");
                Assert.True(bounds.Top >= -Tolerance && bounds.Bottom <= height + Tolerance, $"sheet is {bounds} in a {height} high window");

                // Six speaker sliders plus the two Done/Reset buttons, all laid out at full size.
                var sliders = MainWindowHarness.Descendants<Slider>(sheet).ToList();
                Assert.Equal(6, sliders.Count);
                Assert.All(sliders, s => Assert.True(s.ActualWidth >= 80, $"{AutomationProperties.GetName(s)} slider is {s.ActualWidth} wide"));
            }
            finally
            {
                MainWindowHarness.Dispose(window);
            }
        }));

        Assert.Empty(errors);
    }

    [Fact]
    public void The_3D_section_shows_two_knobs_and_the_Dolby_note_when_Dolby_is_installed()
    {
        var errors = _wpf.Run(() => MainWindowHarness.CaptureBindingErrors(() =>
        {
            var vm = new FakeMainViewModel(15) { SurroundActive = true, SurroundAmountEnabled = true, DolbyInstalled = true, ShowDolbyNote = true };
            var window = MainWindowHarness.Open(vm, MainWindowHarness.DefaultWidth, 1400); // tall enough to show the whole sidebar
            try
            {
                MainWindowHarness.Snapshot(window, "surround_section", MainWindowHarness.DefaultWidth, 1400);
                var knobs = MainWindowHarness.Descendants<Knob>(MainWindowHarness.Root(window)).ToList();
                Assert.Equal(2, knobs.Count);
                Assert.All(knobs, k => Assert.True(k.ActualWidth >= 48 && k.ActualHeight >= 48, "knob too small"));
                Assert.Contains(MainWindowHarness.Descendants<Button>(MainWindowHarness.Root(window)),
                    b => Equals(b.Content, "Open Dolby Access") && b.ActualWidth > 0);
            }
            finally
            {
                MainWindowHarness.Dispose(window);
            }
        }));

        Assert.Empty(errors);
    }

    [Fact]
    public void The_app_volume_popover_lists_programs_without_binding_errors()
    {
        var errors = _wpf.Run(() => MainWindowHarness.CaptureBindingErrors(() =>
        {
            var view = new AppMixerView { DataContext = new FakeAppMixer() };
            var host = new Border { Background = (Brush)Application.Current.Resources["app-bg-bottom"], Child = view };
            // The rows are generated during the first pass, so lay out until the size settles.
            for (int pass = 0; pass < 3; pass++)
            {
                host.Measure(new Size(400, 600));
                host.Arrange(new Rect(host.DesiredSize));
                host.UpdateLayout();
                host.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            }

            var sliders = MainWindowHarness.Descendants<Slider>(view).ToList();
            var mutes = MainWindowHarness.Descendants<System.Windows.Controls.Primitives.ToggleButton>(view).ToList();
            Assert.Equal(4, sliders.Count);
            Assert.Equal(4, mutes.Count);
            Assert.True(mutes[2].IsChecked, "the muted program should show as muted");
            Assert.True(host.DesiredSize.Width <= 360, $"popover is {host.DesiredSize.Width} wide");

            SnapshotElement(host, "app_volume_popover");
        }));

        Assert.Empty(errors);
    }

    [Fact]
    public void A_knob_is_a_slider_to_screen_readers_and_clamps_its_value()
    {
        _wpf.Run(() =>
        {
            var knob = new Knob { Minimum = 0, Maximum = 1, Value = 0.25 };
            var peer = UIElementAutomationPeer.CreatePeerForElement(knob);

            Assert.Equal(AutomationControlType.Slider, peer.GetAutomationControlType());
            Assert.Equal(0.25, knob.Fraction, 6);
            knob.Value = 3;
            Assert.Equal(1, knob.Value);
            Assert.Equal(1, knob.Fraction, 6);
            Assert.True(knob.Focusable && knob.IsTabStop);
        });
    }

    private static void SnapshotElement(FrameworkElement element, string name)
    {
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(
            (int)Math.Ceiling(element.ActualWidth), (int)Math.Ceiling(element.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(element);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        Directory.CreateDirectory(MainWindowHarness.SnapshotDirectory);
        using var file = File.Create(Path.Combine(MainWindowHarness.SnapshotDirectory, name + ".png"));
        encoder.Save(file);
    }
}
