namespace BambuBar.Core.App;

/// <summary>Stops camera workers and releases views before their shared renderer and the tray.
/// Each phase runs on the UI thread, including cleanup after a failed or timed-out phase.</summary>
public static class ShutdownSequence
{
    public static void Release(IEnumerable<CameraFeed> cameras, Action closeViews, Action releaseGraphics,
        Action stopPrintersAndServices, Action disposeTray, Action disposeWidgets, Action<string, Action> step)
    {
        step("camera streams", () => CameraFeed.CloseAll(cameras, TimeSpan.FromSeconds(3)));
        step("views", closeViews);
        step("3d", releaseGraphics);
        step("printer services", stopPrintersAndServices);
        step("tray", disposeTray);
        step("widgets", disposeWidgets);
    }
}
