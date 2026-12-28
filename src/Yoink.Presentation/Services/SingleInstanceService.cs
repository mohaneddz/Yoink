using System.Security.Cryptography;
using System.Text;
using Yoink.Domain.Settings;
namespace Yoink.Presentation.Services;

/// <summary>Keeps one queue owner per Windows session and lets subsequent launches show it.</summary>
public sealed class SingleInstanceService : IDisposable
{
    private readonly Mutex _instance;
    private readonly EventWaitHandle _activation;
    private RegisteredWaitHandle? _listener;
    public bool IsPrimary { get; }

    public SingleInstanceService(string? name = null)
    {
        name ??= DefaultName;
        _activation = new EventWaitHandle(false, EventResetMode.AutoReset, name + ".Activate");
        // The lifetime of the named handle identifies the owner; no thread-affine mutex ownership is needed.
        _instance = new Mutex(false, name, out var created);
        IsPrimary = created;
    }

    /// <summary>A copy with its own data folder has its own queue, so it may run beside the installed app.</summary>
    public static string DefaultName => DataLocation.IsCustom
        ? @"Local\Yoink.Desktop." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(DataLocation.Root.ToUpperInvariant())))[..16]
        : @"Local\Yoink.Desktop";

    public void ActivateExisting() => _activation.Set();

    public void Listen(Action activate)
    {
        _listener = ThreadPool.RegisterWaitForSingleObject(_activation, (_, _) => activate(), null, Timeout.Infinite, executeOnlyOnce: false);
    }

    public void Dispose()
    {
        _listener?.Unregister(null);
        _activation.Dispose();
        _instance.Dispose();
    }
}
