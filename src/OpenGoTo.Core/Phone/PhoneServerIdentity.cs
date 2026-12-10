using System.Net;
using System.Net.NetworkInformation;
using System.Security.Cryptography.X509Certificates;

namespace OpenGoTo.Core.Phone;

/// <summary>
/// This computer's addresses on the network, and a server certificate naming them, kept up to date while the
/// server runs. A laptop often moves between networks during a night out: started on the home WiFi, it then
/// joins the telescope's own. The phone page's links and QR codes must then show the new address, and the
/// certificate must name it, or the phone refuses the page (or gives it no compass, camera or location).
/// </summary>
/// <remarks>
/// It looks again whenever the system reports an address change, and every <see cref="CheckInterval"/>
/// in case that report never comes (a service, some Linux setups) or the certificate is near its end.
/// </remarks>
public sealed class PhoneServerIdentity : IDisposable
{
    private sealed record Current(IReadOnlyList<IPAddress> Addresses, X509Certificate2 Certificate);

    private readonly string _folder;
    private readonly X509Certificate2 _authority;
    private readonly Func<IReadOnlyList<IPAddress>> _localAddresses;
    private readonly Lock _gate = new();
    private readonly SemaphoreSlim _nudge = new(0);
    private readonly CancellationTokenSource _stop = new();
    private volatile Current _current;
    private bool _started;

    /// <param name="localAddresses">Where the addresses come from (tests); normally <see cref="PhoneCertificates.LocalAddresses"/>.</param>
    public PhoneServerIdentity(string folder, X509Certificate2 authority, Func<IReadOnlyList<IPAddress>>? localAddresses = null)
    {
        _folder = folder;
        _authority = authority;
        _localAddresses = localAddresses ?? PhoneCertificates.LocalAddresses;
        var addresses = _localAddresses();
        _current = new(addresses, PhoneCertificates.LoadOrCreateServerCertificate(folder, authority, addresses));
    }

    /// <summary>How often to look again without being told of a change.</summary>
    public static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(30);

    /// <summary>The addresses a phone can reach this computer at, most likely first.</summary>
    public IReadOnlyList<IPAddress> Addresses => _current.Addresses;

    /// <summary>The certificate to serve HTTPS with now (ask for each connection: it can change).</summary>
    public X509Certificate2 Certificate => _current.Certificate;

    /// <summary>Raised on a background thread once the addresses or the certificate changed.</summary>
    public event EventHandler<PhoneServerIdentityChange>? Changed;

    /// <summary>Raised on a background thread when looking again failed; the next look tries again.</summary>
    public event EventHandler<Exception>? RefreshFailed;

    /// <summary>
    /// Looks at the addresses now, and makes a new certificate if the one in use doesn't name them all or is
    /// near its end. True if anything changed.
    /// </summary>
    public bool Refresh()
    {
        PhoneServerIdentityChange change;
        lock (_gate)
        {
            var now = _current;
            var addresses = _localAddresses();
            bool covered = PhoneCertificates.Covers(now.Certificate, addresses);
            if (covered && addresses.SequenceEqual(now.Addresses)) return false;
            var certificate = covered ? now.Certificate : PhoneCertificates.LoadOrCreateServerCertificate(_folder, _authority, addresses);
            // The one it replaces is not disposed: a connection may still be setting up with it.
            _current = new(addresses, certificate);
            change = new(addresses, !ReferenceEquals(certificate, now.Certificate));
        }
        Changed?.Invoke(this, change);
        return true;
    }

    /// <summary>Starts watching for network changes.</summary>
    public void Start()
    {
        if (_started) return;
        _started = true;
        NetworkChange.NetworkAddressChanged += OnNetworkChanged;
        _ = WatchAsync(_stop.Token);
    }

    private void OnNetworkChanged(object? sender, EventArgs e)
    {
        if (_nudge.CurrentCount == 0) _nudge.Release();
    }

    private async Task WatchAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (await _nudge.WaitAsync(CheckInterval, ct))
                {
                    // A change comes as a burst of reports (address, gateway, DNS): let it settle, then look once.
                    await Task.Delay(TimeSpan.FromSeconds(2), ct);
                    while (_nudge.Wait(0)) { }
                }
                Refresh();
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                RefreshFailed?.Invoke(this, ex);
            }
        }
    }

    public void Dispose()
    {
        if (_started) NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
        _stop.Cancel();
    }
}

/// <summary>What changed: the addresses now, and whether a new certificate was made for them.</summary>
public sealed record PhoneServerIdentityChange(IReadOnlyList<IPAddress> Addresses, bool NewCertificate);
