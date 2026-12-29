using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace odm.ui.bulk {

	/// <summary>
	/// The connection check's files, written as things happen: a table to open in a spreadsheet,
	/// and the requests and replies behind each problem. Safe to use from several threads.
	/// </summary>
	public sealed class ConnectionLog : IDisposable {
		readonly object gate = new object();
		readonly StreamWriter table;
		StreamWriter details;

		public static string DefaultFolder {
			get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "ODM connection checks"); }
		}

		public ConnectionLog(string folder) {
			Directory.CreateDirectory(folder);
			var name = Path.Combine(folder, "connection-check " + DateTime.Now.ToString("yyyy-MM-dd HH.mm.ss", CultureInfo.InvariantCulture));
			TablePath = name + ".csv";
			DetailsPath = name + " details.txt";
			table = new StreamWriter(TablePath, false, new UTF8Encoding(true)) { AutoFlush = true };
			table.WriteLine("Time (this PC),Time (UTC),Camera,Address,Problem,What,Detail,Camera clock minus PC (seconds),Camera time zone");
		}

		public string TablePath { get; private set; }
		public string DetailsPath { get; private set; }

		public void Write(string camera, string address, CheckEntry e) {
			var local = e.Utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
			var utc = e.Utc.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
			var offset = e.Offset != null ? Math.Round(e.Offset.Value.TotalSeconds).ToString(CultureInfo.InvariantCulture) : "";
			lock (gate) {
				if (closed) return;
				table.WriteLine(string.Join(",", new[] { local, utc, Cell(camera), Cell(address), e.IsProblem ? "yes" : "", Cell(e.What), Cell(e.Detail), offset, Cell(e.TimeZone) }));
				if (e.Exchange == null) return;
				if (details == null) details = new StreamWriter(DetailsPath, false, new UTF8Encoding(true)) { AutoFlush = true };
				details.WriteLine("======== {0} (UTC {1})  {2} {3}\r\n{4}: {5}\r\n\r\n{6}\r\n", local, utc, camera, address, e.What, e.Detail, e.Exchange);
			}
		}
		bool closed;

		/// <summary>Quoted for CSV. Camera text must not start a spreadsheet formula.</summary>
		public static string Cell(string s) {
			s = (s ?? "").Replace("\r", " ").Replace("\n", " ");
			if (s.Length > 0 && "=+-@\t".Contains(s[0])) s = "'" + s;
			return s.IndexOfAny(new[] { ',', '"' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
		}

		public void Dispose() {
			lock (gate) {
				if (closed) return;
				closed = true;
				table.Dispose();
				if (details != null) details.Dispose();
			}
		}
	}
}
