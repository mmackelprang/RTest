using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Radio.Web.Services.Remote;

/// <summary>
/// The address a phone on the house network uses for <c>/remote</c>. The console's own page is opened as
/// <c>localhost</c>, which means the phone itself to a phone, so the host is looked up here. It is read each time
/// it is asked for, because the router can hand out another address.
/// </summary>
public static class RemoteAddress
{
  /// <summary>The address for the QR code, or null when the machine has no usable IPv4 address.</summary>
  public static string? Find(string baseUri) => For(baseUri, Pick(LocalAddresses()));

  internal static string? For(string baseUri, IPAddress? host) =>
    host is null ? null : new UriBuilder(baseUri) { Host = host.ToString(), Path = "remote" }.Uri.ToString();

  /// <summary>
  /// An address on a network with a gateway comes first. That is the house network; the console's cable to the
  /// phone adapter and a Docker bridge have none.
  /// </summary>
  internal static IPAddress? Pick(IEnumerable<(IPAddress Address, bool HasGateway)> addresses) =>
    addresses
      .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork
        && !IPAddress.IsLoopback(a.Address)
        && a.Address.GetAddressBytes() is not [169, 254, ..])
      .OrderByDescending(a => a.HasGateway)
      .Select(a => a.Address)
      .FirstOrDefault();

  private static List<(IPAddress, bool)> LocalAddresses()
  {
    var found = new List<(IPAddress, bool)>();
    foreach (var network in NetworkInterface.GetAllNetworkInterfaces())
    {
      if (network.OperationalStatus is not (OperationalStatus.Up or OperationalStatus.Unknown))
      {
        continue;
      }

      var properties = network.GetIPProperties();
      var hasGateway = properties.GatewayAddresses.Any(g =>
        g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));
      found.AddRange(properties.UnicastAddresses.Select(a => (a.Address, hasGateway)));
    }

    return found;
  }
}
