using Skua.Core.Models.Servers;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Skua.Manager.Avalonia.Services.Servers;

public interface IServerCatalogService
{
    IReadOnlyList<Server> Servers { get; }
    event Action<IReadOnlyList<Server>>? ServersLoaded;

    Task<IReadOnlyList<Server>> LoadServersAsync();
    Task RefreshPingsAsync(bool force = false);
    IReadOnlyList<string> GetServerNames();
}
