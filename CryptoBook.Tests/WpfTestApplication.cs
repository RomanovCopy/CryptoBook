using System.Globalization;
using System.Windows;
using System.Windows.Threading;

using Xunit;

[assembly: AssemblyFixture(typeof(CryptoBook.Tests.WpfTestApplication))]

namespace CryptoBook.Tests;

public sealed class WpfTestApplication : IAsyncDisposable
{
    private static readonly SemaphoreSlim TestScope = new(1, 1);
    private static readonly TaskCompletionSource DispatcherStopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static readonly Lazy<Task<Application>> SharedApplication = new(StartApplication);

    internal static Task RunAsync(Action<Application> test) => RunAsync(application =>
    {
        test(application);
        return Task.CompletedTask;
    });

    internal static async Task RunAsync(Func<Application, Task> test)
    {
        await TestScope.WaitAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
        try
        {
            Application application = await SharedApplication.Value.ConfigureAwait(false);
            Task execution = application.Dispatcher.InvokeAsync(() => RunTestAsync(application, test)).Task.Unwrap();
            Task completed = await Task.WhenAny(execution, DispatcherStopped.Task).ConfigureAwait(false);
            await completed.ConfigureAwait(false);
            if(completed == DispatcherStopped.Task)
                throw new InvalidOperationException("The WPF application dispatcher shut down during a test.");
        }
        finally { TestScope.Release(); }
    }

    private static Task<Application> StartApplication()
    {
        var started = new TaskCompletionSource<Application>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                started.SetResult(application);
                application.Run();
                DispatcherStopped.TrySetResult();
            }
            catch(Exception exception)
            {
                started.TrySetException(exception);
                DispatcherStopped.TrySetException(exception);
            }
        }) { IsBackground = true, Name = "CryptoBook WPF test application" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return started.Task;
    }

    private static async Task RunTestAsync(Application application, Func<Application, Task> test)
    {
        ResourceDictionary resources = application.Resources;
        Window? mainWindow = application.MainWindow;
        CultureInfo? culture = CultureInfo.DefaultThreadCurrentCulture;
        CultureInfo? uiCulture = CultureInfo.DefaultThreadCurrentUICulture;
        application.Resources = new ResourceDictionary();
        try { await test(application); }
        finally
        {
            try
            {
                foreach(Window window in application.Windows.OfType<Window>().ToArray())
                    window.Close();
            }
            finally
            {
                application.MainWindow = mainWindow;
                application.Resources = resources;
                CultureInfo.DefaultThreadCurrentCulture = culture;
                CultureInfo.DefaultThreadCurrentUICulture = uiCulture;
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if(!SharedApplication.IsValueCreated || DispatcherStopped.Task.IsCompleted) return;
        Application application = await SharedApplication.Value.ConfigureAwait(false);
        await application.Dispatcher.InvokeAsync(() => application.Shutdown()).Task.ConfigureAwait(false);
        await DispatcherStopped.Task.ConfigureAwait(false);
    }
}
