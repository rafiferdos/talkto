using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Talkto.Core.Orb;

namespace Talkto.App.Views.Orb;

/// <summary>A test bench for the orb (open with --orb-bench): buttons for every state and a pretend voice. Not part of the normal app.</summary>
internal sealed partial class OrbSpikeWindow : Window
{
    private readonly DispatcherQueueTimer _voice;
    private double _t;

    public OrbSpikeWindow()
    {
        InitializeComponent();
        _voice = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _voice.Interval = TimeSpan.FromMilliseconds(33);
        _voice.Tick += (_, _) =>
        {   // syllables: a slow rhythm with some noise, and a pause now and then
            _t += 0.033;
            double syl = Math.Max(0, Math.Sin(_t * 9)) * (0.5 + 0.5 * Math.Sin(_t * 1.7));
            Orb.PushLevel((float)(syl * 0.35 * (0.6 + 0.4 * Random.Shared.NextDouble())));
        };
        Closed += (_, _) => _voice.Stop();
    }

    private void Idle_Click(object s, RoutedEventArgs e) { _voice.Stop(); Orb.PushLevel(0); Orb.Mode = OrbMode.Idle; }
    private void Listen_Click(object s, RoutedEventArgs e) { Orb.Mode = OrbMode.Listening; _voice.Start(); }
    private void Think_Click(object s, RoutedEventArgs e) { _voice.Stop(); Orb.PushLevel(0); Orb.Mode = OrbMode.Thinking; }
    private void Pulse_Click(object s, RoutedEventArgs e) => Orb.Pulse();
    private void Happy_Click(object s, RoutedEventArgs e) => Orb.SetTone("Happy");
    private void Sad_Click(object s, RoutedEventArgs e) => Orb.SetTone("Sad");
    private void Angry_Click(object s, RoutedEventArgs e) => Orb.SetTone("Angry");
    private void Default_Click(object s, RoutedEventArgs e) => Orb.SetTone(null);
    private void Restart_Click(object s, RoutedEventArgs e) => Orb.Restart();
}
