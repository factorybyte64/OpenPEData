using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace OpenPEData.Viewer;

/// <summary>The monitorings that run: of blocks, tags and data blocks, several at once. The mark in the status bar moves on with
/// every answer of the CPU while one of them runs.</summary>
internal sealed class MonitorActivity(FrameworkElement frame, Shape mark)
{
    private static readonly Brush Live = LadDiagram.Fill("#2EA043");
    private static readonly Brush Waiting = LadDiagram.Fill("#B8BEC6");
    private readonly HashSet<CancellationTokenSource> _running = [], _waiting = [];

    /// <summary>A monitoring has started.</summary>
    public event Action<CancellationTokenSource>? Started;
    /// <summary>A monitoring has ended.</summary>
    public event Action<CancellationTokenSource>? Ended;

    public void Start(CancellationTokenSource owner)
    {
        if (!_running.Add(owner)) return;
        mark.Fill = Live;
        frame.Visibility = Visibility.Visible;
        Started?.Invoke(owner);
    }

    /// <summary>Values have arrived.</summary>
    public void Step(CancellationTokenSource owner)
    {
        if (!_running.Contains(owner)) return;
        _waiting.Remove(owner);
        double next = Canvas.GetLeft(mark) is var left && !double.IsNaN(left) ? left + 8 : 0;
        Canvas.SetLeft(mark, next > 56 ? -8 : next);
        mark.Fill = Live;
    }

    /// <summary>Nothing arrives at the moment.</summary>
    public void Idle(CancellationTokenSource owner)
    {
        if (_running.Contains(owner)) _waiting.Add(owner);
        if (_running.Count > 0 && _waiting.Count == _running.Count) mark.Fill = Waiting;
    }

    public void Stop(CancellationTokenSource owner)
    {
        if (!_running.Remove(owner)) return;
        _waiting.Remove(owner);
        if (_running.Count == 0) frame.Visibility = Visibility.Collapsed;
        else if (_waiting.Count == _running.Count) mark.Fill = Waiting;
        Ended?.Invoke(owner);
    }
}
