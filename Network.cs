using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Windows.Devices.WiFiDirect;
using Windows.Security.Credentials;

namespace Ferry
{
    internal sealed class Link
    {
        internal string Name, Adapter;
        internal IPAddress IP, Mask;
        internal bool Direct, Wifi, Virtual;
        public override string ToString() => Name + "   ·   " + IP;
        public bool Local(IPAddress address)
        {
            var host = IP.GetAddressBytes();
            var ip = address.GetAddressBytes();
            var mask = Mask.GetAddressBytes();
            if (ip.Length != 4 || host.Length != 4 || mask.Length != 4 || mask[0] == 0) return false;
            for (int i = 0; i < 4; i++)
                if ((ip[i] & mask[i]) != (host[i] & mask[i])) return false;
            return true;
        }

        internal static bool Private(IPAddress ip)
        {
            var a = ip.GetAddressBytes();
            return a.Length == 4 && (a[0] == 10 || (a[0] == 192 && a[1] == 168) ||
                (a[0] == 172 && a[1] >= 16 && a[1] <= 31));
        }
        internal static List<Link> Scan()
        {
            var all = new List<Link>();
            try {
                foreach (var nic in NetworkInterface.GetAllNetworkInterfaces()) {
                    if (nic.OperationalStatus != OperationalStatus.Up) continue;
                    bool wifi = nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211;
                    if (!wifi && nic.NetworkInterfaceType != NetworkInterfaceType.Ethernet &&
                        nic.NetworkInterfaceType != NetworkInterfaceType.GigabitEthernet) continue;
                    string desc = nic.Description.ToLowerInvariant();
                    bool direct = desc.Contains("wi-fi direct") || desc.Contains("wifi direct");
                    try {
                        foreach (var u in nic.GetIPProperties().UnicastAddresses) {
                            if (u.Address.AddressFamily != AddressFamily.InterNetwork || !Private(u.Address) ||
                                u.IPv4Mask == null || u.IPv4Mask.Equals(IPAddress.Any)) continue;
                            all.Add(new Link { Name=nic.Name, Adapter=nic.Id, IP=u.Address, Mask=u.IPv4Mask,
                                Direct=direct, Wifi=wifi, Virtual=desc.Contains("virtual") || desc.Contains("hyper-v") ||
                                desc.Contains("vpn") || desc.Contains("vmware") || nic.Name.StartsWith("vEthernet") });
                        }
                    } catch (NetworkInformationException) { }
                }
            } catch (NetworkInformationException) { }
            return all.OrderBy(l=>l.Virtual && !l.Direct).ThenByDescending(l=>l.Wifi).ToList();
        }
        internal bool Present() => Scan().Any(x=>x.Adapter==Adapter && x.IP.Equals(IP) && x.Mask.Equals(Mask));
    }

    internal static class RandomText
    {
        public static byte[] Bytes(int count) {
            var data = new byte[count];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(data);
            return data;
        }
        public static string Token() => Convert.ToBase64String(Bytes(18)).Replace('+','-').Replace('/','_');
        public static string Easy(int length) {
            const string abc = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
            return new string(Bytes(length).Select(b=>abc[b & 31]).ToArray());
        }
    }

    internal sealed class DirectWifi : IDisposable
    {
        private WiFiDirectAdvertisementPublisher publisher;
        public string Name {get; private set;}
        public string Key {get; private set;}
        public string JoinCode => "WIFI:T:WPA;S:" + Name + ";P:" + Key + ";;";
        public bool Running => publisher != null && publisher.Status == WiFiDirectAdvertisementPublisherStatus.Started;

        public async Task<Link> Open()
        {
            if (Radio.IsOn() == false) throw new InvalidOperationException("Turn on Wi-Fi in Windows, then try again. You can leave it disconnected.");
            var existing = Link.Scan();
            publisher = new WiFiDirectAdvertisementPublisher();
            var ad = publisher.Advertisement;
            ad.IsAutonomousGroupOwnerEnabled = true;
            ad.LegacySettings.IsEnabled = true;
            Name = "Ferry-" + RandomText.Easy(5);
            Key = RandomText.Easy(14);
            ad.LegacySettings.Ssid = Name;
            ad.LegacySettings.Passphrase = new PasswordCredential {Password=Key};
            publisher.Start();
            for (int i=0; i<48; i++) {
                await Task.Delay(300);
                if (publisher == null) throw new OperationCanceledException();
                if (publisher.Status == WiFiDirectAdvertisementPublisherStatus.Aborted ||
                    publisher.Status == WiFiDirectAdvertisementPublisherStatus.Stopped) break;
                if (Running) {
                    var link = Link.Scan().FirstOrDefault(n=>n.Direct && !existing.Any(x=>x.Adapter==n.Adapter && x.IP.Equals(n.IP)));
                    if (link != null) return link;
                }
            }
            throw new InvalidOperationException("Windows couldn't create a local network. Check that Wi-Fi is on and Mobile hotspot is off, or use Same network.");
        }
        public void Dispose()
        {
            var p = publisher;
            publisher = null;
            try {
                if (p != null && p.Status != WiFiDirectAdvertisementPublisherStatus.Stopped &&
                    p.Status != WiFiDirectAdvertisementPublisherStatus.Aborted) p.Stop();
            } catch { }
        }
    }
}
