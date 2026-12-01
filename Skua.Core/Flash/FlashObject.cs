using Newtonsoft.Json;
using Skua.Core.Interfaces;
using System.Diagnostics;

namespace Skua.Core.Flash;

public class FlashObject<T> : IFlashObject<T>, IDisposable
{
    private bool _disposed;

    public IFlashUtil FlashUtil { get; init; }
    public int ID { get; private set; }

    public FlashObject(int id, IFlashUtil flashUtil)
    {
        ID = id;
        FlashUtil = flashUtil;
    }

    public T? Value
    {
        get
        {
            try
            {
                return JsonConvert.DeserializeObject<T>(FlashUtil.Call("lnkGetValue", ID)!);
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"FlashObject<{typeof(T).Name}>.Value failed for ID {ID}: {ex.Message}");
                return default;
            }
        }

        set => FlashUtil.Call("lnkSetValue", ID, value!);
    }

    public IFlashObject<R> GetChild<R>(string path)
    {
        return new FlashObject<R>(FlashUtil.Call<int>("lnkGetChild", ID, path), FlashUtil);
    }

    public void ClearChild(string path)
    {
        FlashUtil.Call("lnkDeleteChild", ID, path);
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        FlashUtil.Call("lnkDestroy", ID);
    }

    public IFlashArray<T> ToArray()
    {
        return new FlashArray<T>(ID, FlashUtil);
    }
}