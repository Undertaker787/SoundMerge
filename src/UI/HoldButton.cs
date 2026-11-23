using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace SoundMerge.UI;

/// <summary>
/// Knopf für Folgenreiches (Entfernen): löst erst aus, wenn man ihn gedrückt hält. Rot, füllt sich beim Halten.
/// Maus oder Leertaste/Eingabe; früh loslassen bricht ab.
/// </summary>
public sealed class HoldButton : Button
{
    public static TimeSpan Hold = TimeSpan.FromSeconds(1.5);
    public event Action? Confirmed;
    readonly DispatcherTimer _t = new() { Interval = TimeSpan.FromMilliseconds(16) };
    readonly string _text;
    DateTime _start;
    bool _down;

    public HoldButton(string text)
    {
        _text = text;
        Content = text;
        SetResourceReference(StyleProperty, typeof(Button));   // eigener Typ bekommt den Button-Stil sonst nicht
        Foreground = R.B("Danger"); BorderBrush = R.B("Danger"); Background = Brushes.Transparent;
        ToolTip = $"Gedrückt halten zum {text}";
        AutomationProperties.SetName(this, text);
        AutomationProperties.SetHelpText(this, "gedrückt halten");
        _t.Tick += (_, _) => Tick();
        PreviewMouseLeftButtonDown += (_, e) => { Begin(); CaptureMouse(); e.Handled = true; };
        PreviewMouseLeftButtonUp += (_, e) => { if (IsMouseCaptured) ReleaseMouseCapture(); Cancel(); e.Handled = true; };
        LostMouseCapture += (_, _) => Cancel();
        PreviewKeyDown += (_, e) => { if (e.Key is Key.Space or Key.Enter) { if (!e.IsRepeat) Begin(); e.Handled = true; } };
        PreviewKeyUp += (_, e) => { if (e.Key is Key.Space or Key.Enter) { Cancel(); e.Handled = true; } };
    }

    void Begin()
    {
        if (_down) return;
        _down = true; _start = DateTime.UtcNow; _t.Start(); Tick();
    }

    void Tick()
    {
        double p = Math.Clamp((DateTime.UtcNow - _start).TotalMilliseconds / Hold.TotalMilliseconds, 0, 1);
        var c = ((SolidColorBrush)R.B("Danger")).Color;
        Background = new LinearGradientBrush(new GradientStopCollection
        {
            new(Color.FromArgb(0x66, c.R, c.G, c.B), 0), new(Color.FromArgb(0x66, c.R, c.G, c.B), p),
            new(Colors.Transparent, p), new(Colors.Transparent, 1),
        }, new Point(0, 0), new Point(1, 0));
        if (p >= 1) { Stop(); Confirmed?.Invoke(); }
    }

    void Cancel()
    {
        if (!_down) return;
        bool early = (DateTime.UtcNow - _start) < Hold;
        Stop();
        if (early) { Content = "Halten …"; var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.4) }; t.Tick += (_, _) => { t.Stop(); Content = _text; }; t.Start(); }
    }

    void Stop() { _down = false; _t.Stop(); Background = Brushes.Transparent; }

    /// <summary>Für den Selbsttest: so tun, als wäre lange genug gehalten worden.</summary>
    public void ConfirmNow() => Confirmed?.Invoke();
}
