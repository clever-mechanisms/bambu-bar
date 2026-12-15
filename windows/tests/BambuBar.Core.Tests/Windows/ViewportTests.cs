using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using BambuBar.Core.Imaging;
using BambuBar.Core.Model;
using BambuBar.Model3D;

namespace BambuBar.Core.Tests.Windows;

public class ViewportTests
{
    [Fact]
    public async Task CloseViewportsDetachesLiveSurfacesBeforeTheDeviceIsReleased()
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var mode = Environment.GetEnvironmentVariable("BAMBUBAR_3D");
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.InvokeAsync(async () =>
            {
                var window = new Window { Width = 380, Height = 320, ShowActivated = false };
                try
                {
                    Environment.SetEnvironmentVariable("BAMBUBAR_3D", "warp");
                    var views = new StackPanel { Orientation = Orientation.Horizontal };
                    window.Content = views;
                    for (int i = 0; i < 2; i++)
                    {
                        var view = new PrinterModelView(150, 200);
                        view.Show(new PrinterArt.Scene { Shape = PrinterShape.H3C, State = JobState.Idle }, false);
                        views.Children.Add(view);
                    }
                    window.Show();
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    Assert.True(PrinterModelView.HasLiveViewports, Renderer3D.Status);
                    PrinterModelView.CloseViewports();
                    Assert.False(PrinterModelView.HasLiveViewports);
                    PrinterModelView.CloseViewports();
                    Renderer3D.ReleaseIfIdle();
                    done.SetResult();
                }
                catch (Exception e) { done.TrySetException(e); }
                finally
                {
                    Environment.SetEnvironmentVariable("BAMBUBAR_3D", mode);
                    window.Close();
                    dispatcher.InvokeShutdown();
                }
            });
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(90), TestContext.Current.CancellationToken);
    }
}
