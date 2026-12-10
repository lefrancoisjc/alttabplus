using System.Drawing.Drawing2D;
using AltTabPlus.I18n;
using AltTabPlus.Native;
using AltTabPlus.Switching;

namespace AltTabPlus.UI;

internal sealed class SwitcherOverlayForm : Form
{
    private const int TileWidth = 252;
    private const int TileHeight = 158;
    private const int Gap = 20;
    private const int FormPadding = 28;
    private const int CaptionHeight = 28;
    private const int CaptionGap = 8;
    private const int TileRadius = 10;
    private const int RingPad = 4;
    private const int BannerHeight = 32;
    private const int GroupHeader = 26;

    private readonly List<SwitchTarget> _root;
    private readonly List<DwmThumbnail> _thumbnails = new();
    private readonly List<(Rectangle Rect, Icon? Icon)> _fallbacks = new();
    private readonly List<Rectangle> _tileRects = new();
    private readonly List<List<Icon>> _icons = new();
    private readonly ToolTip _previewToolTip = new() { ShowAlways = true };
    private readonly Rectangle? _monitorWorkArea;
    private List<SwitchTarget> _view;
    private SwitchTarget? _expanded;
    private string _filter = string.Empty;
    private int _columns;
    private int _selectedIndex;
    private int _hoveredTile = -1;
    private int _hoveredWindow = -1;
    private bool _active = true;

    public event Action<SwitchTarget>? TileActivated;
    public event Action? CloseRequested;
    public event Action? InteractionRequested;

    public SwitcherOverlayForm(List<SwitchTarget> targets, Rectangle? monitorWorkArea = null, IntPtr foreground = default)
    {
        _monitorWorkArea = monitorWorkArea;
        _root = new List<SwitchTarget>(targets);
        _view = _root;
        ApplyView();
        if (_monitorWorkArea.HasValue)
        {
            _selectedIndex = _view.Count > 1 && _view[0].Windows.Any(w => w.Handle == foreground) ? 1 : 0;
        }

        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        ShowInTaskbar = false;
        BackColor = OverlayTheme.Backdrop;
        DoubleBuffered = false;

        Rebuild(initial: true);
        MouseDown += OnOverlayMouseDown;
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TOOLWINDOW;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        OverlayTheme.ApplyWindowChrome(Handle);
    }

    public void Reload(List<SwitchTarget> targets)
    {
        var selectedHandles = Selected?.Windows.Select(w => w.Handle).ToHashSet() ?? new HashSet<IntPtr>();
        _root.Clear();
        _root.AddRange(targets);
        if (_expanded is not null)
        {
            _expanded = _root.FirstOrDefault(t =>
                t.IsGroup && t.Windows.Select(w => w.Handle).ToHashSet().SetEquals(_expanded.Windows.Select(w => w.Handle)));
        }

        ApplyView();
        if (selectedHandles.Count > 0)
        {
            var index = _view.FindIndex(t => t.Windows.Any(w => selectedHandles.Contains(w.Handle)));
            if (index >= 0)
            {
                _selectedIndex = index;
            }
        }

        Rebuild();
    }

    public bool TryBack()
    {
        if (_filter.Length > 0)
        {
            _filter = string.Empty;
            ApplyView();
            Rebuild();
            return true;
        }

        return CollapseGroup();
    }

    public void AppendFilter(char ch)
    {
        if (char.IsControl(ch))
        {
            return;
        }

        _filter += ch;
        ApplyView();
        Rebuild();
    }

    public void SetSharedFilter(string filter)
    {
        var selectedHandles = Selected?.Windows.Select(w => w.Handle).ToHashSet();
        _filter = filter;
        ApplyView();
        var index = selectedHandles is null ? -1
            : _view.FindIndex(t => t.Windows.Any(w => selectedHandles.Contains(w.Handle)));
        _selectedIndex = Math.Max(0, index);
        Rebuild();
    }

    public void SetActive(bool active)
    {
        _active = active;
        Invalidate();
    }

    public bool HasSelection => _view.Count > 0;
    public bool IsExpanded => _expanded is not null;
    public bool IsAtEdge(bool reverse) =>
        !HasSelection || (reverse ? _selectedIndex == 0 : _selectedIndex == _view.Count - 1);

    public void SelectEdge(bool reverse)
    {
        if (HasSelection)
        {
            Highlight(reverse ? _view.Count - 1 : 0);
        }
    }

    public void SelectTarget(SwitchTarget target)
    {
        var index = _view.IndexOf(target);
        if (index >= 0)
        {
            Highlight(index);
        }
    }

    public void BackspaceFilter()
    {
        if (_filter.Length == 0)
        {
            return;
        }

        _filter = _filter[..^1];
        ApplyView();
        Rebuild();
    }

    public bool ExpandSelected()
    {
        if (_expanded is not null || Selected is not { IsGroup: true } group)
        {
            return false;
        }

        _expanded = group;
        ApplyView();
        Rebuild();
        return true;
    }

    private bool CollapseGroup()
    {
        if (_expanded is not { } group)
        {
            return false;
        }

        _expanded = null;
        ApplyView();
        var index = _view.IndexOf(group);
        if (index >= 0)
        {
            _selectedIndex = index;
        }

        Rebuild();
        return true;
    }

    public void CloseSelected()
    {
        Selected?.Close();
        CloseRequested?.Invoke();
    }

    public void StepSameApp(bool reverse)
    {
        if (Selected is null || _view.Count == 0)
        {
            return;
        }

        var pid = Selected.ProcessId;
        var same = _view
            .Select((t, i) => (t, i))
            .Where(x => x.t.ProcessId == pid)
            .Select(x => x.i)
            .ToList();
        if (same.Count < 2)
        {
            return;
        }

        var pos = same.IndexOf(_selectedIndex);
        if (pos < 0)
        {
            pos = 0;
        }

        var next = same[(pos + (reverse ? -1 : 1) + same.Count) % same.Count];
        Highlight(next);
    }

    public void Step(bool reverse)
    {
        if (_view.Count == 0)
        {
            return;
        }

        Highlight((_selectedIndex + (reverse ? -1 : 1) + _view.Count) % _view.Count);
    }

    public void MoveSelection(int dx, int dy)
    {
        if (dx == 0 && dy < 0 && CollapseGroup())
        {
            return;
        }

        if (_view.Count == 0 || _columns <= 0)
        {
            return;
        }

        var row = _selectedIndex / _columns;
        var col = _selectedIndex % _columns;

        if (dx != 0)
        {
            var rowStart = row * _columns;
            var rowCount = Math.Min(_columns, _view.Count - rowStart);
            var nextCol = (col + dx) % rowCount;
            if (nextCol < 0)
            {
                nextCol += rowCount;
            }

            Highlight(rowStart + nextCol);
            return;
        }

        if (dy > 0 && ExpandSelected())
        {
            return;
        }

        if (dy == 0)
        {
            return;
        }

        var lastRow = (_view.Count - 1) / _columns;
        var nextRow = row + dy;
        if (nextRow < 0) nextRow = lastRow;
        else if (nextRow > lastRow) nextRow = 0;

        Highlight(Math.Min(_view.Count - 1, nextRow * _columns + col));
    }

    public void Commit(SwitchTarget? target = null) => (target ?? Selected)?.Activate();

    private SwitchTarget? Selected =>
        _selectedIndex >= 0 && _selectedIndex < _view.Count ? _view[_selectedIndex] : null;

    private int Banner => _filter.Length > 0 || _expanded is not null ? BannerHeight : 0;

    private void ApplyView()
    {
        IEnumerable<SwitchTarget> source = _expanded is { } group
            ? group.Windows.Select(w => new SwitchTarget { IsGroup = false, Windows = new() { w } })
            : _root;
        _view = source.Where(t => t.Matches(_filter)).ToList();
        _selectedIndex = !_monitorWorkArea.HasValue && _expanded is null && _filter.Length == 0 && _view.Count > 1 ? 1 : 0;
        if (_selectedIndex >= _view.Count)
        {
            _selectedIndex = Math.Max(0, _view.Count - 1);
        }
    }

    private void Rebuild(bool initial = false)
    {
        ClearHover();
        DisposeThumbnails();
        DisposeIcons();
        _tileRects.Clear();
        _columns = ComputeColumns();
        BuildLayout();
        PositionOnActiveMonitor();
        if (!initial && IsHandleCreated)
        {
            RegisterThumbnails();
            Invalidate();
        }
    }

    private int ComputeColumns()
    {
        var count = Math.Max(_view.Count, 1);
        var work = _monitorWorkArea ?? Screen.FromPoint(Cursor.Position).WorkingArea;
        var usable = Math.Max(TileWidth, work.Width * 9 / 10 - FormPadding * 2);
        var maxCols = Math.Max(1, (usable + Gap) / (TileWidth + Gap));
        return Math.Min(count, maxCols);
    }

    private void BuildLayout()
    {
        var count = Math.Max(_view.Count, 1);
        var rows = (count + _columns - 1) / _columns;
        var rowStride = TileHeight + CaptionGap + CaptionHeight + Gap;
        var banner = Banner;

        Width = FormPadding * 2 + _columns * TileWidth + (_columns - 1) * Gap;
        Height = FormPadding * 2 + banner + rows * (TileHeight + CaptionGap + CaptionHeight) + Math.Max(0, rows - 1) * Gap;

        for (var i = 0; i < _view.Count; i++)
        {
            var target = _view[i];
            var col = i % _columns;
            var row = i / _columns;
            var left = FormPadding + col * (TileWidth + Gap);
            var top = FormPadding + banner + row * rowStride;
            var tile = new Rectangle(left, top, TileWidth, TileHeight);
            _tileRects.Add(tile);
            _icons.Add(CollectIcons(target));
        }
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        OverlayTheme.ApplyWindowChrome(Handle);
        RegisterThumbnails();
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        OverlayTheme.PrepareGraphics(e.Graphics);
        base.OnPaint(e);

        if (_monitorWorkArea.HasValue && _active)
        {
            using var pen = new Pen(OverlayTheme.Accent, 2.4f);
            using var path = OverlayTheme.RoundedRect(new Rectangle(4, 4, Width - 9, Height - 9), TileRadius);
            e.Graphics.DrawPath(pen, path);
        }

        if (Banner > 0)
        {
            using var brush = new SolidBrush(OverlayTheme.CaptionMuted);
            var text = _expanded is not null
                ? (_filter.Length > 0 ? Loc.GroupBackFilter(_filter) : Loc.GroupBack)
                : Loc.FilterBanner(_filter);
            e.Graphics.DrawString(text, OverlayTheme.TitleFont, brush, FormPadding, 10);
        }

        for (var i = 0; i < _tileRects.Count; i++)
        {
            DrawTileChrome(e.Graphics, i);
            DrawCaption(e.Graphics, i);
        }

        DrawFallbackPreviews(e.Graphics);
        DrawHoveredPreview(e.Graphics);
        if (_monitorWorkArea.HasValue && _view.Count == 0)
        {
            using var brush = new SolidBrush(OverlayTheme.CaptionMuted);
            e.Graphics.DrawString(Loc.NoWindows, OverlayTheme.TitleFont, brush, FormPadding, FormPadding + Banner);
        }
    }

    private void DrawTileChrome(Graphics g, int index)
    {
        var tile = _tileRects[index];
        var selected = index == _selectedIndex && (!_monitorWorkArea.HasValue || _active);
        var hovered = index == _hoveredTile;
        var ring = Rectangle.Inflate(tile, RingPad, RingPad);

        using var path = OverlayTheme.RoundedRect(ring, TileRadius);
        using var pen = new Pen(selected || hovered ? OverlayTheme.Accent : OverlayTheme.IdleRing,
            selected ? 2.4f : hovered ? 2f : 1.2f);
        g.DrawPath(pen, path);

        if (_view[index].IsGroup)
        {
            DrawGroupBadge(g, tile, _monitorWorkArea.HasValue);
        }

        if (selected)
        {
            using var glow = new Pen(OverlayTheme.AccentSoft, 6f);
            glow.LineJoin = LineJoin.Round;
            using var glowPath = OverlayTheme.RoundedRect(Rectangle.Inflate(ring, 3, 3), TileRadius + 2);
            g.DrawPath(glow, glowPath);
        }
    }

    private void DrawCaption(Graphics g, int index)
    {
        var tile = _tileRects[index];
        var selected = (index == _selectedIndex && (!_monitorWorkArea.HasValue || _active)) || index == _hoveredTile;
        var caption = new Rectangle(tile.Left, tile.Bottom + CaptionGap, tile.Width, CaptionHeight);
        var textLeft = caption.Left + DrawIconStack(g, caption, _icons[index]);

        using var brush = new SolidBrush(selected ? OverlayTheme.Caption : OverlayTheme.CaptionMuted);
        var textRect = new RectangleF(textLeft, caption.Top + 4, caption.Right - textLeft, caption.Height - 4);
        using var format = new StringFormat
        {
            Alignment = StringAlignment.Near,
            LineAlignment = StringAlignment.Center,
            Trimming = StringTrimming.EllipsisCharacter,
            FormatFlags = StringFormatFlags.NoWrap,
        };
        g.DrawString(_view[index].DisplayTitle, OverlayTheme.TitleFont, brush, textRect, format);
    }

    private static List<Icon> CollectIcons(SwitchTarget target)
    {
        var icons = new List<Icon>();
        var seen = new HashSet<uint>();
        foreach (var window in target.Windows)
        {
            if (!seen.Add(window.ProcessId))
            {
                continue;
            }

            var icon = WindowIcon.TryGet(window.Handle);
            if (icon is not null)
            {
                icons.Add(icon);
            }
        }

        return icons;
    }

    private static int DrawIconStack(Graphics g, Rectangle caption, List<Icon> icons)
    {
        if (icons.Count == 0)
        {
            return 0;
        }

        const int size = 16;
        const int step = 9;
        var shown = Math.Min(icons.Count, 4);
        using var ring = new SolidBrush(OverlayTheme.Backdrop);
        for (var i = shown - 1; i >= 0; i--)
        {
            var x = caption.Left + i * step;
            var y = caption.Top + 4;
            g.FillEllipse(ring, x - 1, y - 1, size + 2, size + 2);
            g.DrawIcon(icons[i], new Rectangle(x, y, size, size));
        }

        return size + (shown - 1) * step + 6;
    }

    private void DisposeIcons()
    {
        foreach (var stack in _icons)
        {
            foreach (var icon in stack)
            {
                icon.Dispose();
            }
        }

        _icons.Clear();
    }

    private void RegisterThumbnails()
    {
        DisposeThumbnails();
        if (!IsHandleCreated)
        {
            return;
        }

        for (var i = 0; i < _view.Count; i++)
        {
            var cells = ThumbnailCells(_tileRects[i], _view[i]);
            for (var c = 0; c < cells.Length; c++)
            {
                var window = _view[i].Windows[c];
                if (!window.IsOnOtherDesktop)
                {
                    var thumb = new DwmThumbnail(Handle, window.Handle, cells[c]);
                    if (thumb.IsLive)
                    {
                        _thumbnails.Add(thumb);
                        continue;
                    }

                    thumb.Dispose();
                }

                _fallbacks.Add((cells[c], WindowIcon.TryGet(window.Handle)));
            }
        }
    }

    private void DrawFallbackPreviews(Graphics g)
    {
        using var fill = new SolidBrush(OverlayTheme.PreviewEmpty);
        foreach (var (rect, icon) in _fallbacks)
        {
            g.FillRectangle(fill, rect);
            if (icon is null)
            {
                continue;
            }

            var size = Math.Clamp(Math.Min(rect.Width, rect.Height) / 3, 24, 64);
            var box = new Rectangle(
                rect.Left + (rect.Width - size) / 2,
                rect.Top + (rect.Height - size) / 2,
                size,
                size);
            g.DrawIcon(icon, box);
        }
    }

    private void DrawHoveredPreview(Graphics g)
    {
        if (_hoveredTile < 0 || _hoveredWindow < 0)
        {
            return;
        }

        var cell = ThumbnailCells(_tileRects[_hoveredTile], _view[_hoveredTile])[_hoveredWindow];
        using var pen = new Pen(OverlayTheme.Accent, 2f);
        g.DrawRectangle(pen, Rectangle.Inflate(cell, 1, 1));
    }

    private static void DrawGroupBadge(Graphics g, Rectangle tile, bool multiMonitor)
    {
        var badge = new Rectangle(tile.Left + 8, tile.Top + 5, tile.Width - 16, 18);
        using var fill = new SolidBrush(OverlayTheme.BadgeFill);
        using var text = new SolidBrush(OverlayTheme.BadgeText);
        using var format = new StringFormat
        {
            Alignment = StringAlignment.Near,
            LineAlignment = StringAlignment.Center,
        };
        g.FillRectangle(fill, badge);
        g.DrawString(multiMonitor ? Loc.ExpandHintMultiMonitor : Loc.ExpandHint, OverlayTheme.BadgeFont, text, badge, format);
    }

    private static Rectangle[] ThumbnailCells(Rectangle tile, SwitchTarget target)
    {
        var inner = Rectangle.Inflate(tile, -2, -2);
        if (target.IsGroup)
        {
            inner.Y += GroupHeader;
            inner.Height = Math.Max(8, inner.Height - GroupHeader);
        }

        var count = target.Windows.Count;
        if (!target.IsGroup || count <= 1)
        {
            return new[] { inner };
        }

        var cols = count <= 2 ? count : 2;
        var rows = (int)Math.Ceiling(count / (double)cols);
        var cellW = inner.Width / cols;
        var cellH = inner.Height / rows;
        var cells = new Rectangle[count];

        for (var i = 0; i < count; i++)
        {
            var col = i % cols;
            var row = i / cols;
            if (count == 3 && i == 2)
            {
                cells[i] = new Rectangle(inner.Left + 2, inner.Top + cellH + 2, inner.Width - 4, cellH - 4);
            }
            else
            {
                cells[i] = new Rectangle(
                    inner.Left + col * cellW + 2,
                    inner.Top + row * cellH + 2,
                    cellW - 4,
                    cellH - 4);
            }
        }

        return cells;
    }

    private void PositionOnActiveMonitor()
    {
        var workingArea = _monitorWorkArea ?? Screen.FromPoint(Cursor.Position).WorkingArea;
        Left = workingArea.Left + (workingArea.Width - Width) / 2;
        Top = workingArea.Top + (workingArea.Height - Height) / 2;
    }

    private void Highlight(int index)
    {
        ClearHover();
        _selectedIndex = index;
        Invalidate();
    }

    private (int Tile, int Window) HitTest(Point point)
    {
        for (var i = 0; i < _tileRects.Count; i++)
        {
            var hit = _tileRects[i];
            hit.Height += CaptionGap + CaptionHeight;
            if (!hit.Contains(point))
            {
                continue;
            }

            if (_expanded is null && _view[i].IsGroup)
            {
                var cells = ThumbnailCells(_tileRects[i], _view[i]);
                for (var c = 0; c < cells.Length; c++)
                {
                    if (cells[c].Contains(point))
                    {
                        return (i, c);
                    }
                }
            }

            return (i, -1);
        }

        return (-1, -1);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var hit = HitTest(e.Location);
        if (hit == (_hoveredTile, _hoveredWindow))
        {
            return;
        }

        _hoveredTile = hit.Tile;
        _hoveredWindow = hit.Window;
        Cursor = hit.Tile >= 0 ? Cursors.Hand : Cursors.Default;
        _previewToolTip.SetToolTip(this, hit.Window >= 0
            ? _view[hit.Tile].Windows[hit.Window].Title
            : null);
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        ClearHover();
        Invalidate();
    }

    private void ClearHover()
    {
        _hoveredTile = -1;
        _hoveredWindow = -1;
        Cursor = Cursors.Default;
        _previewToolTip.SetToolTip(this, null);
    }

    private void OnOverlayMouseDown(object? sender, MouseEventArgs e)
    {
        if (e.Button is not (MouseButtons.Left or MouseButtons.Middle))
        {
            return;
        }

        var hit = HitTest(e.Location);
        if (hit.Tile < 0)
        {
            return;
        }

        InteractionRequested?.Invoke();
        Highlight(hit.Tile);
        if (e.Button == MouseButtons.Middle)
        {
            CloseSelected();
        }
        else if (Selected is { } selected)
        {
            var target = hit.Window >= 0
                ? new SwitchTarget { IsGroup = false, Windows = new() { selected.Windows[hit.Window] } }
                : selected;
            TileActivated?.Invoke(target);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _previewToolTip.Dispose();
        }

        base.Dispose(disposing);
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        DisposeThumbnails();
        DisposeIcons();
        base.OnHandleDestroyed(e);
    }

    private void DisposeThumbnails()
    {
        foreach (var thumb in _thumbnails)
        {
            thumb.Dispose();
        }

        _thumbnails.Clear();
        foreach (var (_, icon) in _fallbacks)
        {
            icon?.Dispose();
        }

        _fallbacks.Clear();
    }
}
