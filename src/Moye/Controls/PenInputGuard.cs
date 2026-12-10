namespace Moye.Controls;

internal sealed class PenInputGuard
{
    private readonly HashSet<int> _hovering = [];
    private const long PacketTimeout = 2000;
    private const long TouchGrace = 400;
    private readonly Dictionary<int, long> _lastPackets = [];
    private long _touchQuietUntil, _thumbnailQuietUntil;

    public void Hover(int id, long now)
    {
        _hovering.Add(id);
        Move(id, now);
        PenActivity(now);
    }

    public void Contact(int id, bool down, long now)
    {
        if (down || _hovering.Contains(id)) Move(id, now);
        else _lastPackets.Remove(id);
        PenActivity(now);
    }

    public void Move(int id, long now) => _lastPackets[id] = now;

    public void Leave(int id, long now)
    {
        _hovering.Remove(id);
        _lastPackets.Remove(id);
        PenActivity(now);
    }

    public void Reset(long now)
    {
        if (PenNearby(now)) PenActivity(now);
        _hovering.Clear();
        _lastPackets.Clear();
    }

    private bool PenNearby(long now, long grace = 0)
    {
        // A missing release expires from the last packet, even if no timer ran.
        foreach (var packet in _lastPackets.Values)
            if (now - packet < PacketTimeout + grace) return true;
        return false;
    }
    private void PenActivity(long now)
    {
        _touchQuietUntil = now + TouchGrace;
        DeferAfterEdit(now);
    }

    public void DeferAfterEdit(long now) => _thumbnailQuietUntil = now + 1000;
    public bool DeferThumbnail(long now) => PenNearby(now) || now < _thumbnailQuietUntil;
    public bool RejectTouch(long now) => PenNearby(now, TouchGrace) || now < _touchQuietUntil;
    public static bool IsPalmSize(double width, double height) =>
        (double.IsFinite(width) && width >= 60) || (double.IsFinite(height) && height >= 60);
}
