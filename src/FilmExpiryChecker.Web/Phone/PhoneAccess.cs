using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using FilmExpiryChecker.Config;
using FilmExpiryChecker.Storage;
using FilmExpiryChecker.Web.Settings;

namespace FilmExpiryChecker.Web.Phone;

/// <summary>Where the app listens: an address (or "localhost", or "*" for every address) and a port.</summary>
public sealed record ListenAt(string Host, int Port);

/// <summary>
/// Discover on a phone on the home Wi-Fi (#113): whether it's on, which port it's on, and which host names a request
/// may give. Read once, as the app starts, so the setting takes effect at the next start, as Settings says.
/// </summary>
public sealed class PhoneAccess
{
    public PhoneAccess(DataFolder data, CurrentSettings settings, IConfiguration configuration)
    {
        // Read before the data folder is set up on a first start: with no settings yet, the phone is off.
        var phone = Settings = File.Exists(data.SettingsFile) ? settings.Load().Phone : new PhoneSettings();
        Enabled = phone.Enabled;
        Port = phone.Port;
        PcHosts = (configuration["AllowedHosts"] ?? "localhost")
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The phone settings as the app started.</summary>
    public PhoneSettings Settings { get; }

    public bool Enabled { get; }

    public int Port { get; }

    /// <summary>The names this PC's own pages accept (AllowedHosts), against DNS rebinding (#49).</summary>
    public IReadOnlySet<string> PcHosts { get; }

    /// <summary>"dad-laptop.local": the name a phone on the home network finds this PC by.</summary>
    public static string LocalName => $"{Dns.GetHostName()}.local".ToLowerInvariant();

    /// <summary>Whether the request came in on the home-network port.</summary>
    public bool IsPhonePort(HttpContext context) => Enabled && context.Connection.LocalPort == Port;

    /// <summary>
    /// Whether the request's host name is one its port accepts: on the home-network port, this PC's <c>.local</c>
    /// name or one of its current network addresses; on the PC's own port, <see cref="PcHosts"/>.
    /// </summary>
    public bool HostAllowed(HttpContext context)
    {
        var host = context.Request.Host.Host.Trim('[', ']');
        if (host.Length == 0) return false;
        if (!IsPhonePort(context)) return PcHosts.Contains("*") || PcHosts.Contains(host);
        return string.Equals(host, LocalName, StringComparison.OrdinalIgnoreCase) || LanAddresses().Contains(host);
    }

    /// <summary>This PC's addresses on its networks now (they can change), loopback left out.</summary>
    public static IReadOnlySet<string> LanAddresses()
    {
        var addresses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
                {
                    var ip = unicast.Address;
                    if (IPAddress.IsLoopback(ip)) continue;
                    if (ip.AddressFamily == AddressFamily.InterNetworkV6) ip = new IPAddress(ip.GetAddressBytes());   // without its %scope
                    addresses.Add(ip.ToString());
                }
            }
        }
        catch (NetworkInformationException)
        {
            // No addresses: only the .local name is accepted.
        }
        return addresses;
    }

    /// <summary>
    /// Where Kestrel listens: null when the phone is off, so the configured addresses (<c>--urls</c>, <c>Urls</c>) are
    /// used as they are. When it's on, endpoints set in code replace the configured ones, so this lists them all: each
    /// configured http address, and every address on the phone's port. Only http addresses are kept.
    /// </summary>
    public static IReadOnlyList<ListenAt>? Endpoints(string? configuredUrls, PhoneSettings phone)
    {
        if (!phone.Enabled) return null;
        var endpoints = new List<ListenAt>();
        foreach (var url in (configuredUrls ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            // "http://*:5187" and "http://+:5187" aren't valid URIs: read them as every address.
            var normal = url.Replace("://*:", "://0.0.0.0:", StringComparison.Ordinal).Replace("://+:", "://0.0.0.0:", StringComparison.Ordinal);
            if (!Uri.TryCreate(normal, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttp) continue;
            var host = uri.Host.Trim('[', ']');
            endpoints.Add(new ListenAt(host == "0.0.0.0" ? "*" : host, uri.Port));
        }
        if (endpoints.All(e => e.Port != phone.Port)) endpoints.Add(new ListenAt("*", phone.Port));
        return endpoints;
    }
}
