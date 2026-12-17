using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using Onvif = onvif.services;

namespace odm.ui.bulk {

	/// <summary>
	/// Network page: hostname, addresses, DNS, time servers, ports and discovery mode.
	/// Hostnames can be edited per camera; DNS, time servers and discovery can be set for
	/// all selected cameras. Addresses and gateways are shown but not changed here.
	/// </summary>
	public sealed class NetworkCategory : BulkCategory {

		public sealed class Row : BulkRow {
			public Row(BulkCamera camera) : base(camera) { }

			internal string LoadedHostname;
			internal string[] SearchDomain;

			string hostname;
			public string Hostname { get { return hostname; } set { Set(ref hostname, value, "Hostname"); } }
			public string Addresses { get; internal set; }
			public string Mac { get; internal set; }
			public string Dns { get; internal set; }
			public string TimeServers { get; internal set; }
			public string Ports { get; internal set; }
			public string Discovery { get; internal set; }
		}

		CheckBox setDns, setNtp, setDiscovery;
		RadioButton dnsDhcp, dnsManual, ntpDhcp, ntpManual;
		TextBox dnsServers, ntpServers;
		ComboBox discovery;

		// Validated by PrepareApply, used by Apply.
		bool applyDns, applyNtp, applyDiscovery, dnsFromDhcp, ntpFromDhcp;
		int renamedCount;
		List<string> dnsList, ntpList;
		Onvif.DiscoveryMode discoveryMode;

		static readonly Regex HostnamePattern = new Regex(@"^[A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?$");

		public override string Title { get { return "Network"; } }
		public override string Hint {
			get {
				return "Network settings as the cameras report them. Edit Hostname cells to rename hosts one by one. " +
					"IP addresses and gateways are not changed here, because a mistake could cut the cameras off; " +
					"use each camera's Network page for those.";
			}
		}

		public override BulkRow CreateRow(BulkCamera camera) { return new Row(camera); }

		public override IEnumerable<BulkColumn> Columns {
			get {
				return new[] {
					new BulkColumn("Hostname", "Hostname", 130, editable: true),
					new BulkColumn("IP addresses", "Addresses", 160),
					new BulkColumn("MAC", "Mac", 120),
					new BulkColumn("DNS", "Dns", 160),
					new BulkColumn("Time servers", "TimeServers", 150),
					new BulkColumn("Ports", "Ports", 140),
					new BulkColumn("Discovery", "Discovery", 95)
				};
			}
		}

		public override IDisposable Load(BulkRow r, Action<Exception> done) {
			var row = (Row)r;
			var s = row.Camera.Session;
			return Bulk.All(done,
				d => Bulk.Call(s.GetHostname(), h => {
					row.LoadedHostname = h != null && h.name != null ? h.name : string.Empty;
					row.Hostname = row.LoadedHostname;
					d(null);
				}, d),
				d => Bulk.Call(s.GetNetworkInterfaces(), nics => {
					var enabled = (nics ?? new Onvif.NetworkInterface[0]).Where(n => n != null && n.enabled).ToList();
					row.Addresses = Bulk.JoinNonEmpty(", ", enabled.Select(FormatIPv4));
					row.Mac = Bulk.JoinNonEmpty(", ", enabled.Select(n => n.info != null ? n.info.hwAddress : null));
					row.Changed("Addresses");
					row.Changed("Mac");
					d(null);
				}, d),
				d => Bulk.Call(s.GetDNS(), dns => {
					row.SearchDomain = dns != null ? dns.searchDomain : null;
					row.Dns = FormatDns(dns);
					row.Changed("Dns");
					d(null);
				}, d),
				d => Bulk.Call(s.GetNTP(), ntp => {
					row.TimeServers = BulkFormat.TimeServers(ntp);
					row.Changed("TimeServers");
					d(null);
				}, d),
				d => Bulk.Call(s.GetNetworkProtocols(), protocols => {
					row.Ports = Bulk.JoinNonEmpty(", ", (protocols ?? new Onvif.NetworkProtocol[0])
						.Where(p => p != null && p.enabled)
						.Select(p => p.name.ToString().ToUpperInvariant() + " " +
							string.Join("/", (p.port ?? new int[0]).Select(x => x.ToString()).ToArray())));
					row.Changed("Ports");
					d(null);
				}, d),
				d => Bulk.Call(s.GetDiscoveryMode(), mode => {
					row.Discovery = mode == Onvif.DiscoveryMode.discoverable ? "Discoverable" : "Hidden";
					row.Changed("Discovery");
					d(null);
				}, d));
		}

		static string FormatIPv4(Onvif.NetworkInterface nic) {
			if (nic.iPv4 == null || !nic.iPv4.enabled || nic.iPv4.config == null) return null;
			var c = nic.iPv4.config;
			if (c.dhcp)
				return c.fromDHCP != null ? FormatAddress(c.fromDHCP) + " (DHCP)" : "DHCP";
			return Bulk.JoinNonEmpty(", ", (c.manual ?? new Onvif.PrefixedIPv4Address[0]).Select(FormatAddress));
		}

		static string FormatAddress(Onvif.PrefixedIPv4Address a) {
			return a == null ? null : a.address + "/" + a.prefixLength;
		}

		static string FormatDns(Onvif.DNSInformation dns) {
			if (dns == null) return string.Empty;
			if (dns.fromDHCP) {
				var list = Bulk.JoinNonEmpty(", ", (dns.dnsFromDHCP ?? new Onvif.IPAddress[0]).Select(FormatIp));
				return list.Length > 0 ? "DHCP: " + list : "DHCP";
			}
			var manual = Bulk.JoinNonEmpty(", ", (dns.dnsManual ?? new Onvif.IPAddress[0]).Select(FormatIp));
			return manual.Length > 0 ? manual : "none";
		}

		static string FormatIp(Onvif.IPAddress ip) {
			if (ip == null) return null;
			return ip.type == Onvif.IPType.iPv6 ? ip.iPv6Address : ip.iPv4Address;
		}

		public override FrameworkElement CreateEditor() {
			setDns = new CheckBox { Content = "DNS servers" };
			dnsDhcp = new RadioButton { GroupName = "bulkDns", Content = "From DHCP", IsChecked = true };
			dnsManual = new RadioButton { GroupName = "bulkDns", Content = "These:" };
			dnsServers = BulkForm.Text(220, "IP addresses, separated by commas");

			setNtp = new CheckBox { Content = "Time servers" };
			ntpDhcp = new RadioButton { GroupName = "bulkNtp", Content = "From DHCP", IsChecked = true };
			ntpManual = new RadioButton { GroupName = "bulkNtp", Content = "These:" };
			ntpServers = BulkForm.Text(220, "Names or IP addresses, separated by commas, such as pool.ntp.org");

			setDiscovery = new CheckBox { Content = "Discovery" };
			discovery = new ComboBox { Width = 160 };
			discovery.Items.Add("Discoverable");
			discovery.Items.Add("Hidden");
			discovery.SelectedIndex = 0;

			// Typing a list picks "These:".
			dnsServers.TextChanged += (s, e) => { if (dnsServers.Text.Length > 0) { dnsManual.IsChecked = true; setDns.IsChecked = true; } };
			ntpServers.TextChanged += (s, e) => { if (ntpServers.Text.Length > 0) { ntpManual.IsChecked = true; setNtp.IsChecked = true; } };

			return new BulkForm()
				.Row(null, BulkForm.Horizontal(setDns, dnsDhcp, dnsManual, dnsServers))
				.Row(null, BulkForm.Horizontal(setNtp, ntpDhcp, ntpManual, ntpServers))
				.Row(null, BulkForm.Horizontal(setDiscovery, discovery))
				.Note("Tick what to change. Edited Hostname cells are written too.")
				.Build();
		}

		public override string PrepareApply(IList<BulkRow> targets) {
			applyDns = setDns.IsChecked == true;
			applyNtp = setNtp.IsChecked == true;
			applyDiscovery = setDiscovery.IsChecked == true;
			dnsFromDhcp = dnsDhcp.IsChecked == true;
			ntpFromDhcp = ntpDhcp.IsChecked == true;
			dnsList = BulkInput.List(dnsServers.Text);
			ntpList = BulkInput.List(ntpServers.Text);
			discoveryMode = discovery.SelectedIndex == 1 ? Onvif.DiscoveryMode.nonDiscoverable : Onvif.DiscoveryMode.discoverable;

			var renamed = targets.Cast<Row>().Where(HostnameChanged).ToList();
			renamedCount = renamed.Count;
			if (!applyDns && !applyNtp && !applyDiscovery && renamed.Count == 0)
				return "Nothing to change. Tick DNS servers, Time servers or Discovery, or edit a Hostname cell.";
			if (applyDns && !dnsFromDhcp) {
				if (dnsList.Count == 0)
					return "Enter the DNS servers' IP addresses, or choose From DHCP.";
				System.Net.IPAddress ignored;
				var bad = dnsList.FirstOrDefault(a => !System.Net.IPAddress.TryParse(a, out ignored));
				if (bad != null)
					return string.Format("\"{0}\" is not an IP address. DNS servers must be given as IP addresses.", bad);
			}
			if (applyNtp && !ntpFromDhcp && ntpList.Count == 0)
				return "Enter the time servers, or choose From DHCP.";
			var badName = renamed.FirstOrDefault(r => !HostnamePattern.IsMatch((r.Hostname ?? string.Empty).Trim()));
			if (badName != null)
				return string.Format("\"{0}\" (on {1}) is not a valid hostname: use letters, digits and hyphens, up to 63 characters.",
					badName.Hostname, badName.Camera.Name);
			return null;
		}

		static bool HostnameChanged(Row r) {
			return r.LoadedHostname != null && (r.Hostname ?? string.Empty).Trim() != r.LoadedHostname;
		}

		public override string Describe() {
			var parts = new List<string>();
			if (renamedCount > 0)
				parts.Add(string.Format("rename {0} host{1}", renamedCount, renamedCount == 1 ? "" : "s"));
			if (applyDns)
				parts.Add(dnsFromDhcp ? "take DNS servers from DHCP" : "set DNS servers to " + string.Join(", ", dnsList.ToArray()));
			if (applyNtp)
				parts.Add(ntpFromDhcp ? "take time servers from DHCP" : "set time servers to " + string.Join(", ", ntpList.ToArray()));
			if (applyDiscovery)
				parts.Add(discoveryMode == Onvif.DiscoveryMode.discoverable ? "make them discoverable" : "hide them from discovery");
			return string.Join(", ", parts.ToArray());
		}

		public override IDisposable Apply(BulkRow r, Action<string, Exception> done) {
			var row = (Row)r;
			var s = row.Camera.Session;
			var steps = new List<Func<Action<Exception>, IDisposable>>();
			if (HostnameChanged(row)) {
				var name = row.Hostname.Trim();
				steps.Add(d => Bulk.Call(s.SetHostname(name), _ => d(null), d));
			}
			if (applyDns) {
				var manual = dnsFromDhcp ? null : dnsList.Select(BulkFormat.ToIPAddress).ToArray();
				var search = row.SearchDomain;	// keep the camera's search domains
				steps.Add(d => Bulk.Call(s.SetDNS(dnsFromDhcp, search, manual), _ => d(null), d));
			}
			if (applyNtp) {
				var manual = ntpFromDhcp ? null : ntpList.Select(BulkFormat.ToNetworkHost).ToArray();
				steps.Add(d => Bulk.Call(s.SetNTP(ntpFromDhcp, manual), _ => d(null), d));
			}
			if (applyDiscovery)
				steps.Add(d => Bulk.Call(s.SetDiscoveryMode(discoveryMode), _ => d(null), d));
			if (steps.Count == 0) {
				done("No change", null);
				return null;
			}
			return Bulk.Sequence(err => done(null, err), steps);
		}
	}
}
