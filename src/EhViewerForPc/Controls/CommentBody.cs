using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Media;
using EhViewerForPc.Core.Online;
using EhViewerForPc.ViewModels;

namespace EhViewerForPc.Controls;

/// <summary>保留整段选择与换行。只在同一链接按下并释放、未拖选时导航。</summary>
public sealed class CommentBody : SelectableTextBlock
{
    public static readonly StyledProperty<CommentItemViewModel?> ItemProperty =
        AvaloniaProperty.Register<CommentBody, CommentItemViewModel?>(nameof(Item));
    public static readonly StyledProperty<IBrush?> LinkBrushProperty =
        AvaloniaProperty.Register<CommentBody, IBrush?>(nameof(LinkBrush));
    public CommentItemViewModel? Item { get => GetValue(ItemProperty); set => SetValue(ItemProperty, value); }
    public IBrush? LinkBrush { get => GetValue(LinkBrushProperty); set => SetValue(LinkBrushProperty, value); }

    protected override Type StyleKeyOverride => typeof(SelectableTextBlock);
    private readonly List<(int Start, int End, Uri Link)> _links = [];
    private static readonly Cursor Hand = new(StandardCursorType.Hand);
    private Point _pressedAt;
    private Uri? _pressed;
    private Uri? _hover;
    private int _keyboardIndex = -1;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != ItemProperty && change.Property != LinkBrushProperty) return;
        _links.Clear();
        _pressed = null;
        _keyboardIndex = -1;
        SetHover(null);
        Inlines!.Clear();
        if (Item is not { } item) return;
        if (item.Comment.Parts.Count == 0)
        {
            Inlines.Add(new Run(item.Text));
            return;
        }
        int offset = 0;
        foreach (var part in item.Comment.Parts)
        {
            var run = new Run(part.Text);
            if ((part.Style & CommentStyle.Bold) != 0) run.FontWeight = FontWeight.Bold;
            if ((part.Style & CommentStyle.Italic) != 0) run.FontStyle = FontStyle.Italic;
            if (part.Link is { } uri)
            {
                if (_links.Count != 0 && ReferenceEquals(_links[^1].Link, uri) && _links[^1].End == offset)
                    _links[^1] = (_links[^1].Start, offset + part.Text.Length, uri);
                else _links.Add((offset, offset + part.Text.Length, uri));
                if (LinkBrush != null) run.Foreground = LinkBrush;
            }
            if (part.Link != null || (part.Style & CommentStyle.Underline) != 0)
                run.TextDecorations = Avalonia.Media.TextDecorations.Underline;
            else if ((part.Style & CommentStyle.Strike) != 0)
                run.TextDecorations = Avalonia.Media.TextDecorations.Strikethrough;
            Inlines.Add(run);
            offset += part.Text.Length;
        }
        Focusable = true;
    }

    internal Uri? LinkAt(Point point)
    {
        if (_links.Count == 0) return null;
        var hit = TextLayout.HitTestPoint(new Point(point.X - Padding.Left, point.Y - Padding.Top));
        if (!hit.IsInside) return null;
        int pos = hit.CharacterHit.FirstCharacterIndex;
        foreach (var range in _links)
            if (pos >= range.Start && pos < range.End) return range.Link;
        return null;
    }

    private void SetHover(Uri? link)
    {
        if (ReferenceEquals(_hover, link)) return;
        _hover = link;
        if (link != null) Cursor = Hand;
        else ClearValue(CursorProperty);
        ToolTip.SetTip(this, link?.AbsoluteUri);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        Point position = e.GetPosition(this);
        if (Math.Abs(position.X - _pressedAt.X) > 4 || Math.Abs(position.Y - _pressedAt.Y) > 4) _pressed = null;
        SetHover(LinkAt(position));
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        SetHover(null);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        _keyboardIndex = -1;
        _pressedAt = e.GetPosition(this);
        _pressed = e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && e.ClickCount == 1 ? LinkAt(_pressedAt) : null;
        base.OnPointerPressed(e);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        Uri? target = _pressed;
        _pressed = null;
        base.OnPointerReleased(e);
        if (target != null && e.InitialPressMouseButton == MouseButton.Left && SelectionStart == SelectionEnd &&
            ReferenceEquals(target, LinkAt(e.GetPosition(this)))) Item?.OpenLinkCommand.Execute(target);
    }

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        if (e.NavigationMethod == NavigationMethod.Tab && _links.Count > 0) SelectLink(0);
    }

    private void SelectLink(int index)
    {
        _keyboardIndex = index;
        SelectionStart = _links[index].Start;
        SelectionEnd = _links[index].End;
        SetHover(_links[index].Link);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (_links.Count > 0 && e.KeyModifiers == KeyModifiers.None)
        {
            if (e.Key is Key.Left or Key.Right)
            {
                int next = _keyboardIndex + (e.Key == Key.Right ? 1 : -1);
                SelectLink((next + _links.Count) % _links.Count);
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Enter && _keyboardIndex >= 0)
            {
                Item?.OpenLinkCommand.Execute(_links[_keyboardIndex].Link);
                e.Handled = true;
                return;
            }
        }
        base.OnKeyDown(e);
    }
}
