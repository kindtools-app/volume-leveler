using System.IO;
using System.Media;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace VolumeLeveler.Services;

/// <summary>
/// The soft Volume Leveler sound (Assets\volume-soft.wav, made by tools\make-sound.py) played once the user has
/// finished changing an app's volume with its slider: after the mouse is released, or 250 ms after the last key press.
/// It plays at the volume the slider now shows (silent at 0 % and for a muted app).
/// Attach with <c>svc:VolumeSound.PlayOnChange="True"</c> on a slider. Changes made by Windows, other apps or the
/// leveler itself never play it. UI thread only.
/// </summary>
public static class VolumeSound
{
    private static readonly TimeSpan SettleDelay = TimeSpan.FromMilliseconds(250);
    private static SoundPlayer? _player;

    /// <summary>The user's setting (Settings → General).</summary>
    public static bool Enabled { get; set; } = true;

    public static readonly DependencyProperty PlayOnChangeProperty = DependencyProperty.RegisterAttached(
        "PlayOnChange", typeof(bool), typeof(VolumeSound), new PropertyMetadata(false, OnPlayOnChangeChanged));

    private static readonly DependencyProperty TimerProperty = DependencyProperty.RegisterAttached(
        "Timer", typeof(DispatcherTimer), typeof(VolumeSound));

    public static bool GetPlayOnChange(DependencyObject d) => (bool)d.GetValue(PlayOnChangeProperty);

    public static void SetPlayOnChange(DependencyObject d, bool value) => d.SetValue(PlayOnChangeProperty, value);

    /// <summary>
    /// Plays the sound now (asynchronously) if the setting is on, at <paramref name="volume"/> (0..1): the volume the
    /// user just gave the app, like the Windows volume slider does. The sound plays in our own audio session, so the
    /// samples are scaled here; at 0 nothing plays.
    /// </summary>
    public static void Play(double volume)
    {
        if (!Enabled || !(volume > 0.005)) return;
        try
        {
            if (_wav is null)
            {
                var info = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/volume-soft.wav"));
                if (info is null) return;
                var buffer = new MemoryStream();
                using (info.Stream) info.Stream.CopyTo(buffer);
                _wav = buffer.ToArray();
            }
            _player?.Stop();
            _player?.Dispose();
            _player = new SoundPlayer(new MemoryStream(Core.Feedback.WavVolume.Scaled(_wav, volume)));
            _player.Play();
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or TimeoutException or FormatException)
        {
            // No sound device or a broken resource: the feedback is optional, stay silent.
        }
    }

    private static byte[]? _wav;

    private static void PlayFor(Slider slider)
    {
        if (slider.DataContext is ViewModels.AppItemViewModel { IsMuted: true }) return; // a muted app gives no feedback
        Play(VolumeOf(slider));
    }

    private static double VolumeOf(Slider slider) =>
        slider.Maximum > slider.Minimum ? (slider.Value - slider.Minimum) / (slider.Maximum - slider.Minimum) : 1.0;

    private static void OnPlayOnChangeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Slider slider) return;
        slider.ValueChanged -= OnValueChanged;
        slider.PreviewMouseLeftButtonUp -= OnMouseUp;
        if ((bool)e.NewValue)
        {
            slider.ValueChanged += OnValueChanged;
            slider.PreviewMouseLeftButtonUp += OnMouseUp;
        }
    }

    private static void OnValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        var slider = (Slider)sender;
        if (!slider.IsMouseOver && !slider.IsKeyboardFocusWithin) return; // changed by Windows, another app or the leveler

        if (slider.GetValue(TimerProperty) is not DispatcherTimer timer)
        {
            timer = new DispatcherTimer { Interval = SettleDelay };
            timer.Tick += (_, _) => OnSettled(slider, timer);
            slider.SetValue(TimerProperty, timer);
        }
        timer.Stop();
        timer.Start();
    }

    private static void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        // Released after dragging: play right away instead of waiting for the timer.
        var slider = (Slider)sender;
        if (slider.GetValue(TimerProperty) is DispatcherTimer { IsEnabled: true } timer)
        {
            timer.Stop();
            slider.Dispatcher.BeginInvoke(() => PlayFor(slider), DispatcherPriority.Input);
        }
    }

    private static void OnSettled(Slider slider, DispatcherTimer timer)
    {
        if (Mouse.LeftButton == MouseButtonState.Pressed && slider.IsMouseCaptureWithin)
            return; // still dragging: the mouse-up plays it
        timer.Stop();
        PlayFor(slider);
    }
}
