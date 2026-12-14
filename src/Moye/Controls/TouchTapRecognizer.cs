using System.Windows;

namespace Moye.Controls;

public enum TouchTapKind { None, TwoFinger, ThreeFinger, DoubleTap }

/// <summary>
/// Recognizes a quick two- or three-finger tap on the paper (undo and redo) and a
/// one-finger double-tap (fit width). Every contact must stay still and each tap must
/// finish quickly; any fourth finger, long hold, drag or cancellation spoils the tap.
/// Owns no WPF state.
/// </summary>
public sealed class TouchTapRecognizer
{
    public const double MaximumDurationMilliseconds = 320;
    public const double MaximumMovement = 14;
    /// <summary>The second tap must land this soon after the first lifts...</summary>
    public const double MaximumDoubleTapIntervalMilliseconds = 300;
    /// <summary>...but not so soon that it is one contact bouncing on the digitizer.</summary>
    public const double MinimumDoubleTapIntervalMilliseconds = 40;
    public const double MaximumDoubleTapDistance = 40;
    private readonly Dictionary<int, Point> _starts = [];
    private int _peak;
    private double _firstDownAt;
    private bool _spoiled;
    private Point? _previousTap;
    private double _previousTapUpAt;

    public int Count => _starts.Count;

    public void Down(int id, Point position, double nowMs)
    {
        if (_starts.Count == 0) { _peak = 0; _spoiled = false; _firstDownAt = nowMs; }
        _starts[id] = position;
        _peak = Math.Max(_peak, _starts.Count);
        if (_peak > 3 || !double.IsFinite(nowMs)) _spoiled = true;
    }

    public void Move(int id, Point position)
    {
        if (_starts.TryGetValue(id, out var start) && (position - start).Length > MaximumMovement) _spoiled = true;
    }

    /// <summary>Returns the recognized tap once the last finger of a valid tap lifts.</summary>
    public TouchTapKind Up(int id, Point position, double nowMs)
    {
        if (!_starts.Remove(id, out var start)) return TouchTapKind.None;
        if ((position - start).Length > MaximumMovement) _spoiled = true;
        if (_starts.Count > 0) return TouchTapKind.None;
        var quick = double.IsFinite(nowMs) && nowMs - _firstDownAt is >= 0 and <= MaximumDurationMilliseconds;
        var valid = !_spoiled && quick;
        var peak = _peak;
        _peak = 0;
        if (valid && peak == 1) return SingleTap(start, nowMs);
        // Anything but a clean one-finger tap breaks a double-tap sequence.
        _previousTap = null;
        return !valid ? TouchTapKind.None : peak switch
        {
            2 => TouchTapKind.TwoFinger,
            3 => TouchTapKind.ThreeFinger,
            _ => TouchTapKind.None
        };
    }

    /// <summary>
    /// A pen, palm, dialog or lost capture ends the current attempt without a tap. An earlier
    /// completed one-finger tap is kept: every fresh gesture, including the second tap of a
    /// double-tap, begins by cancelling the previous one, and the short interval expires it.
    /// </summary>
    public void Cancel()
    {
        _starts.Clear();
        _peak = 0;
        _spoiled = true;
    }

    private TouchTapKind SingleTap(Point position, double upAt)
    {
        var gap = _firstDownAt - _previousTapUpAt;
        if (_previousTap is { } previous && gap is >= MinimumDoubleTapIntervalMilliseconds and <= MaximumDoubleTapIntervalMilliseconds &&
            (position - previous).Length <= MaximumDoubleTapDistance)
        {
            // A third tap starts a new pair rather than repeating the double-tap.
            _previousTap = null;
            return TouchTapKind.DoubleTap;
        }
        _previousTap = position;
        _previousTapUpAt = upAt;
        return TouchTapKind.None;
    }
}
