using System.Net;
using Radio.Web.Services.Remote;
using Xunit;

namespace Radio.Web.Tests.Services.Remote;

/// <summary>The address the QR code gives a phone (<see cref="RemoteAddress"/>).</summary>
public class RemoteAddressTests
{
  private static (IPAddress Address, bool HasGateway) Ip(string address, bool hasGateway) =>
    (IPAddress.Parse(address), hasGateway);

  [Fact]
  public void TheNetworkWithAGatewayWins_WhateverTheOrder()
  {
    // The console's cable to the phone adapter, or a Docker bridge, has no gateway; the house WiFi has.
    var picked = RemoteAddress.Pick([Ip("172.17.0.1", false), Ip("192.168.86.50", true)]);

    Assert.Equal("192.168.86.50", picked?.ToString());
  }

  [Fact]
  public void WithoutAnyGateway_AnOrdinaryAddressIsStillUsed()
  {
    Assert.Equal("192.168.1.9", RemoteAddress.Pick([Ip("192.168.1.9", false)])?.ToString());
  }

  [Theory]
  [InlineData("127.0.0.1")]
  [InlineData("169.254.10.20")]
  [InlineData("fd4b:6a47::1")]
  public void AddressesAPhoneCannotUse_AreNeverPicked(string address)
  {
    Assert.Null(RemoteAddress.Pick([Ip(address, true)]));
  }

  [Theory]
  [InlineData("http://localhost:5002/", "http://192.168.86.50:5002/remote")]
  [InlineData("http://radio:5002/", "http://192.168.86.50:5002/remote")]
  [InlineData("http://localhost/", "http://192.168.86.50/remote")]
  public void TheHostIsReplacedAndThePortKept(string baseUri, string expected)
  {
    Assert.Equal(expected, RemoteAddress.For(baseUri, IPAddress.Parse("192.168.86.50")));
  }

  [Fact]
  public void WithNoNetwork_ThereIsNoAddress()
  {
    Assert.Null(RemoteAddress.For("http://localhost:5002/", null));
  }
}
