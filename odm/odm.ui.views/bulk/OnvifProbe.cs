using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

namespace odm.ui.bulk {

	/// <summary>A camera's refusal: its SOAP fault or HTTP error.</summary>
	public sealed class ProbeFault : Exception {
		static readonly string[] LoginCodes = { "NotAuthorized", "FailedAuthentication", "InvalidSecurity", "MessageExpired" };

		public ProbeFault(int status, IEnumerable<string> codes, string reason) : base(Text(status, codes, reason)) {
			var list = codes.ToList();
			IsLoginRefused = status == 401 || list.Any(c => LoginCodes.Any(l => c.IndexOf(l, StringComparison.OrdinalIgnoreCase) >= 0));
			IsNotSupported = list.Any(c => c.IndexOf("NotSupported", StringComparison.OrdinalIgnoreCase) >= 0);
		}

		public bool IsLoginRefused { get; private set; }
		public bool IsNotSupported { get; private set; }

		static string Text(int status, IEnumerable<string> codes, string reason) {
			return Bulk.JoinNonEmpty(", ", new[] { "HTTP " + status, codes.LastOrDefault(), reason });
		}
	}

	/// <summary>
	/// A bare ONVIF client for the connection check. ODM's own sessions stamp their logins with
	/// the camera's clock, which hides a camera whose clock is wrong; here the caller chooses the
	/// time, so it can log in as other software does. Calls block.
	/// </summary>
	public sealed class OnvifProbe {
		static readonly XNamespace soap = "http://www.w3.org/2003/05/soap-envelope";
		static readonly XNamespace wsa = "http://www.w3.org/2005/08/addressing";
		static readonly XNamespace wsse = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd";
		static readonly XNamespace wsu = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd";
		const string DigestType = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-username-token-profile-1.0#PasswordDigest";
		const string Base64Type = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-soap-message-security-1.0#Base64Binary";

		readonly NetworkCredential login;
		readonly object gate = new object();
		HttpWebRequest current;
		bool aborted;

		public OnvifProbe(NetworkCredential login) {
			this.login = login != null && !string.IsNullOrEmpty(login.UserName) ? login : null;
		}

		public bool HasLogin { get { return login != null; } }

		/// <summary>The last request and reply, without what the login could be recovered from.</summary>
		public string LastExchange { get; private set; }

		/// <summary>Ends the call in progress and refuses later ones, except those that ask to run anyway.</summary>
		public void Abort() {
			lock (gate) {
				aborted = true;
				if (current != null) current.Abort();
			}
		}

		/// <summary>
		/// Sends a SOAP body and returns the reply's. created stamps the login; null sends none.
		/// target, when given, is addressed with WS-Addressing, as event subscriptions need.
		/// </summary>
		public XElement Call(Uri address, string action, XElement body, DateTime? created, IEnumerable<XElement> target = null,
				int timeout = 10000, bool evenIfAborted = false) {
			var header = new XElement(soap + "Header");
			if (target != null) {
				header.Add(new XElement(wsa + "Action", action), new XElement(wsa + "To", address.OriginalString),
					new XElement(wsa + "MessageID", "urn:uuid:" + Guid.NewGuid()));
				foreach (var parameter in target)
					header.Add(new XElement(parameter));
			}
			XElement token = null;
			if (created != null && login != null)
				header.Add(new XElement(wsse + "Security", token = Token(created.Value)));
			var envelope = new XElement(soap + "Envelope", header, new XElement(soap + "Body", body));
			var bytes = Encoding.UTF8.GetBytes(envelope.ToString(SaveOptions.DisableFormatting));
			if (token != null) {
				token.Element(wsse + "Password").Value = "(removed)";
				token.Element(wsse + "Nonce").Value = "(removed)";
			}
			LastExchange = "POST " + address + "\r\n" + envelope + "\r\n\r\n(no reply)";

			var request = (HttpWebRequest)WebRequest.Create(address);
			lock (gate) {
				if (aborted && !evenIfAborted) throw new OperationCanceledException();
				current = request;
			}
			request.Method = "POST";
			request.ContentType = "application/soap+xml; charset=utf-8; action=\"" + action + "\"";
			request.Proxy = null;
			request.KeepAlive = false;
			request.ConnectionGroupName = "connection check";	// long polls must not use up ODM's own connections
			request.Timeout = request.ReadWriteTimeout = timeout;
			request.ServicePoint.Expect100Continue = false;
			HttpWebResponse response;
			try {
				using (var stream = request.GetRequestStream()) stream.Write(bytes, 0, bytes.Length);
				response = (HttpWebResponse)request.GetResponse();
			} catch (WebException err) {
				response = err.Response as HttpWebResponse;
				if (response == null) throw;
			} finally {
				lock (gate) current = null;
			}
			string text;
			int status = (int)response.StatusCode;
			using (response)
			using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8)) text = reader.ReadToEnd();
			LastExchange = "POST " + address + "\r\n" + envelope + "\r\n\r\nHTTP " + status + "\r\n" + text;
			return Body(status, text);
		}

		static XElement Body(int status, string text) {
			XElement reply = null;
			try {
				var root = XElement.Parse(text);
				var body = root.Elements().FirstOrDefault(e => e.Name.LocalName == "Body");
				reply = body != null ? body.Elements().FirstOrDefault() : null;
			} catch (System.Xml.XmlException) { }
			if (reply != null && reply.Name.LocalName == "Fault") {
				var codes = reply.Descendants().Where(e => e.Name.LocalName == "Value").Select(e => e.Value.Trim().Split(':').Last()).ToList();
				var reason = reply.Descendants().FirstOrDefault(e => e.Name.LocalName == "Text" || e.Name.LocalName == "faultstring");
				throw new ProbeFault(status, codes, reason != null ? reason.Value.Trim() : null);
			}
			if (status >= 400 || reply == null)
				throw new ProbeFault(status, new string[0], reply == null ? "the reply isn't SOAP" : null);
			return reply;
		}

		XElement Token(DateTime utc) {
			var nonce = new byte[16];
			using (var random = new RNGCryptoServiceProvider()) random.GetBytes(nonce);
			var created = utc.ToString(@"yyyy\-MM\-dd\THH\:mm\:ss\.fff\Z");
			byte[] digest;
			using (var sha = SHA1.Create())
				digest = sha.ComputeHash(nonce.Concat(Encoding.UTF8.GetBytes(created)).Concat(Encoding.UTF8.GetBytes(login.Password)).ToArray());
			return new XElement(wsse + "UsernameToken",
				new XElement(wsse + "Username", login.UserName),
				new XElement(wsse + "Password", new XAttribute("Type", DigestType), Convert.ToBase64String(digest)),
				new XElement(wsse + "Nonce", new XAttribute("EncodingType", Base64Type), Convert.ToBase64String(nonce)),
				new XElement(wsu + "Created", created));
		}
	}
}
