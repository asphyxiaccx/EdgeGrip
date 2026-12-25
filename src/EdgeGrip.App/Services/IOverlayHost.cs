using EdgeGrip.Core;

namespace EdgeGrip.App.Services;

public readonly record struct ActiveHandleState(
    bool Visible,
    nint TargetHwnd,
    RectI TargetVisibleRect,
    RectI InteractiveBounds,
    ResizeEdge Edge,
    PointI Cursor,
    int Dpi,
    bool IsDragging
);

public interface IOverlayHost : IDisposable
{
    void UpdateActiveHandle(ActiveHandleState state, AppSettings settings);
    void UpdateAmbientTarget(WindowSnapshot? foregroundEligible, AppSettings settings);
    void HideActiveImmediate();
    void HideAll();
    event Action<PointI>? ActiveHandleLeftButtonDown;
}
