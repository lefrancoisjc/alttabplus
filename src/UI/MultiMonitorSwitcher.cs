using AltTabPlus.Switching;

namespace AltTabPlus.UI;

internal sealed class MultiMonitorSwitcher : IDisposable
{
    internal readonly record struct Monitor(IntPtr Handle, Rectangle WorkArea);

    private readonly List<(Monitor Monitor, SwitcherOverlayForm Overlay)> _overlays = new();
    private int _activeIndex;
    private string _filter = string.Empty;

    public event Action<SwitchTarget>? TileActivated;
    public event Action? CloseRequested;

    public MultiMonitorSwitcher(
        IReadOnlyList<Monitor> monitors, List<SwitchTarget> targets, IntPtr activeMonitor, IntPtr foreground)
    {
        foreach (var monitor in monitors)
        {
            var monitorTargets = targets.Where(t => t.Windows[0].MonitorHandle == monitor.Handle).ToList();
            var overlay = new SwitcherOverlayForm(monitorTargets, monitor.WorkArea, foreground);
            var index = _overlays.Count;
            overlay.InteractionRequested += () => SetActive(index);
            overlay.TileActivated += target => TileActivated?.Invoke(target);
            overlay.CloseRequested += () => CloseRequested?.Invoke();
            _overlays.Add((monitor, overlay));
        }

        if (_overlays.Count == 0)
        {
            throw new ArgumentException("At least one monitor is required.", nameof(monitors));
        }

        var activeIndex = _overlays.FindIndex(item => item.Monitor.Handle == activeMonitor);
        var initialTarget = targets.FirstOrDefault(target => !target.Windows.Any(window => window.Handle == foreground))
            ?? targets.FirstOrDefault();
        if (initialTarget is not null)
        {
            activeIndex = _overlays.FindIndex(item => item.Monitor.Handle == initialTarget.Windows[0].MonitorHandle);
            if (activeIndex >= 0)
            {
                _overlays[activeIndex].Overlay.SelectTarget(initialTarget);
            }
        }

        SetActive(activeIndex >= 0 ? activeIndex : 0);
    }

    private SwitcherOverlayForm Active => _overlays[_activeIndex].Overlay;
    public bool Visible => _overlays.Any(item => item.Overlay.Visible);
    public bool HasSelection => Active.HasSelection;
    public bool CanDisplay(IReadOnlyList<Monitor> monitors, IEnumerable<SwitchTarget> targets)
    {
        var known = _overlays.Select(item => item.Monitor.Handle).ToHashSet();
        return monitors.Count == _overlays.Count
            && monitors.All(monitor => _overlays.Any(item => item.Monitor == monitor))
            && targets.All(target => known.Contains(target.Windows[0].MonitorHandle));
    }

    public void Show()
    {
        foreach (var (_, overlay) in _overlays)
        {
            overlay.Show();
        }
    }

    public void NextMonitor()
    {
        for (var step = 1; step <= _overlays.Count; step++)
        {
            var index = (_activeIndex + step) % _overlays.Count;
            if (_overlays[index].Overlay.HasSelection)
            {
                SetActive(index);
                return;
            }
        }
    }
    public void Step(bool reverse)
    {
        if (!Active.IsExpanded && Active.IsAtEdge(reverse))
        {
            var direction = reverse ? -1 : 1;
            for (var step = 1; step < _overlays.Count; step++)
            {
                var index = (_activeIndex + direction * step + _overlays.Count) % _overlays.Count;
                if (_overlays[index].Overlay.HasSelection)
                {
                    SetActive(index);
                    Active.SelectEdge(reverse);
                    return;
                }
            }
        }

        Active.Step(reverse);
    }

    public void MoveSelection(int dx, int dy)
    {
        if (dx != 0 && dy == 0 && !Active.IsExpanded)
        {
            Step(dx < 0);
        }
        else
        {
            Active.MoveSelection(dx, dy);
        }
    }
    public void StepSameApp(bool reverse) => Active.StepSameApp(reverse);
    public void CloseSelected() => Active.CloseSelected();
    public void Commit(SwitchTarget? target = null) => Active.Commit(target);

    public void AppendFilter(char ch)
    {
        if (!char.IsControl(ch))
        {
            SetFilter(_filter + ch);
        }
    }

    public void BackspaceFilter()
    {
        if (_filter.Length > 0)
        {
            SetFilter(_filter[..^1]);
        }
    }

    public bool TryBack()
    {
        if (_filter.Length > 0)
        {
            SetFilter(string.Empty);
            return true;
        }

        return Active.TryBack();
    }

    public void Reload(List<SwitchTarget> targets)
    {
        foreach (var (monitor, overlay) in _overlays)
        {
            overlay.Reload(targets.Where(t => t.Windows[0].MonitorHandle == monitor.Handle).ToList());
        }
    }

    private void SetFilter(string filter)
    {
        _filter = filter;
        foreach (var (_, overlay) in _overlays)
        {
            overlay.SetSharedFilter(filter);
        }
    }

    private void SetActive(int index)
    {
        _activeIndex = index;
        for (var i = 0; i < _overlays.Count; i++)
        {
            _overlays[i].Overlay.SetActive(i == index);
        }
    }

    public void Dispose()
    {
        foreach (var (_, overlay) in _overlays)
        {
            overlay.Close();
            overlay.Dispose();
        }
    }
}
