using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Skua.Tests;

public sealed class DependencyInjectionTests
{
    [Fact]
    public void ManagerContainer_ValidatesAllRegistrationsOnBuild()
    {
        ServiceCollection services = new();
        Skua.Manager.Avalonia.App.ConfigureServices(services, () => false);

        using ServiceProvider provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true
        });

        Assert.NotNull(provider);
    }

    [Fact]
    public void AppContainer_ValidatesAllRegistrationsOnBuild()
    {
        ServiceCollection services = new();
        Skua.App.Avalonia.App.ConfigureServices(services);

        using ServiceProvider provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true
        });

        Assert.NotNull(provider);
    }
}
