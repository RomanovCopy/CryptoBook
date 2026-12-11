using System.Windows;
using System.Windows.Threading;

using Xunit;

namespace CryptoBook.Tests;

[Collection("Settings UI")]
public sealed class WpfTestApplicationTests
{
    [WpfFact]
    public async Task ReusesApplicationDispatcherAndIsolatesResourcesAcrossCallers()
    {
        var caller = Dispatcher.CurrentDispatcher;
        var key = new object();
        Application? firstApplication = null;
        await WpfTestApplication.RunAsync(async application =>
        {
            Assert.NotSame(caller, application.Dispatcher);
            Assert.Same(application, Application.Current);
            await Dispatcher.Yield(DispatcherPriority.Background);
            application.Dispatcher.VerifyAccess();
            application.Resources[key] = new object();
            firstApplication = application;
        });

        await Task.Run(() => WpfTestApplication.RunAsync(application =>
        {
            application.Dispatcher.VerifyAccess();
            Assert.Same(firstApplication, application);
            Assert.False(application.Resources.Contains(key));
        }));
    }
}
