using System;
using System.Linq;
using Onvif = onvif.services;

namespace odm.ui.bulk {

	/// <summary>Text and value conversions for the bulk tabs (no UI, so unit-testable).</summary>
	public static class BulkFormat {

		/// <summary>A camera clock's offset from this PC: "in sync", "+4 s", "-1 h 2 min".</summary>
		public static string ClockOffset(TimeSpan offset) {
			var abs = offset.Duration();
			if (abs.TotalSeconds < 2) return "in sync";
			var sign = offset < TimeSpan.Zero ? "-" : "+";
			if (abs.TotalMinutes < 1) return string.Format("{0}{1} s", sign, (int)abs.TotalSeconds);
			if (abs.TotalHours < 1) return string.Format("{0}{1} min {2} s", sign, abs.Minutes, abs.Seconds);
			if (abs.TotalDays < 1) return string.Format("{0}{1} h {2} min", sign, (int)abs.TotalHours, abs.Minutes);
			return string.Format("{0}{1} days", sign, (int)abs.TotalDays);
		}

		/// <summary>The time servers an NTP setting names: "DHCP: …", a list, or "none".</summary>
		public static string TimeServers(Onvif.NTPInformation ntp) {
			if (ntp == null) return string.Empty;
			if (ntp.fromDHCP) {
				var list = Bulk.JoinNonEmpty(", ", (ntp.ntpFromDHCP ?? new Onvif.NetworkHost[0]).Select(Host));
				return list.Length > 0 ? "DHCP: " + list : "DHCP";
			}
			var manual = Bulk.JoinNonEmpty(", ", (ntp.ntpManual ?? new Onvif.NetworkHost[0]).Select(Host));
			return manual.Length > 0 ? manual : "none";
		}

		public static string Host(Onvif.NetworkHost h) {
			if (h == null) return null;
			switch (h.type) {
				case Onvif.NetworkHostType.iPv6: return h.iPv6Address;
				case Onvif.NetworkHostType.dns: return h.dnSname;
				default: return h.iPv4Address;
			}
		}

		/// <summary>A time server given as an IP address or a DNS name.</summary>
		public static Onvif.NetworkHost ToNetworkHost(string server) {
			System.Net.IPAddress ip;
			if (System.Net.IPAddress.TryParse(server, out ip)) {
				if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
					return new Onvif.NetworkHost { type = Onvif.NetworkHostType.iPv6, iPv6Address = server };
				return new Onvif.NetworkHost { type = Onvif.NetworkHostType.iPv4, iPv4Address = server };
			}
			return new Onvif.NetworkHost { type = Onvif.NetworkHostType.dns, dnSname = server };
		}

		/// <summary>A DNS server address; it must be an IP address.</summary>
		public static Onvif.IPAddress ToIPAddress(string address) {
			var ip = System.Net.IPAddress.Parse(address);
			if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
				return new Onvif.IPAddress { type = Onvif.IPType.iPv6, iPv6Address = address };
			return new Onvif.IPAddress { type = Onvif.IPType.iPv4, iPv4Address = address };
		}
	}
}
