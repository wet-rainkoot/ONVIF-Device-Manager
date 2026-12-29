using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Xml.Linq;

namespace odm.tests
{
    /// <summary>
    /// An in-process ONVIF camera for tests, modelled on Dahua-based cameras set to H.265:
    /// Media1 returns an encoder record with only its token and name, the true settings are in
    /// Media2, and overlays take only custom positions. It keeps what it is told, and logs
    /// every request. Anything it doesn't know gets an ActionNotSupported fault.
    /// </summary>
    public sealed class FakeCamera : IDisposable
    {
        public sealed class Request
        {
            public string Service;   // the last part of the path: device_service, media_service, media2_service…
            public string Operation;
            public XElement Body;
        }

        const string Envelope =
            "<?xml version='1.0' encoding='utf-8'?><s:Envelope xmlns:s='http://www.w3.org/2003/05/soap-envelope'" +
            " xmlns:tt='http://www.onvif.org/ver10/schema' xmlns:tds='http://www.onvif.org/ver10/device/wsdl'" +
            " xmlns:trt='http://www.onvif.org/ver10/media/wsdl' xmlns:tr2='http://www.onvif.org/ver20/media/wsdl'" +
            " xmlns:timg='http://www.onvif.org/ver20/imaging/wsdl' xmlns:ter='http://www.onvif.org/ver10/error'>" +
            "<s:Body>{0}</s:Body></s:Envelope>";
        const string NotSupported =
            "<s:Fault><s:Code><s:Value>s:Receiver</s:Value><s:Subcode><s:Value>ter:ActionNotSupported</s:Value></s:Subcode></s:Code>" +
            "<s:Reason><s:Text xml:lang='en'>Optional Action Not Implemented</s:Text></s:Reason></s:Fault>";

        static readonly XNamespace tt = "http://www.onvif.org/ver10/schema";
        static readonly XNamespace tr2 = "http://www.onvif.org/ver20/media/wsdl";

        readonly HttpListener listener = new HttpListener();
        readonly object gate = new object();
        readonly List<Request> requests = new List<Request>();
        readonly List<XElement> osds = new List<XElement>();
        readonly Dictionary<string, XElement> encoders = new Dictionary<string, XElement>();
        List<string> scopes = new List<string> {
            "onvif://www.onvif.org/Profile/Streaming", "onvif://www.onvif.org/Profile/T",
            "onvif://www.onvif.org/name/General", "onvif://www.onvif.org/location/country/china" };
        string hostname = "IPC";
        int nextOsd = 10;

        /// <summary>How far the camera's UTC is off, as when it wrongly shifts it for daylight saving.</summary>
        public TimeSpan ClockOffset;
        /// <summary>Its true local time minus UTC, when it reports local time.</summary>
        public TimeSpan? LocalOffset;
        public string TimeZoneText = "CST-8:00:00";
        /// <summary>When set, ONVIF calls need "admin" and this password, stamped within 5 minutes of the camera's clock.</summary>
        public string OnvifPassword;
        public int LoginFailures;
        public bool RenewWorks = true;
        readonly HashSet<string> subscriptions = new HashSet<string>();
        readonly Queue<string> motion = new Queue<string>();
        int nextSubscription = 1;

        public DateTime Clock { get { return DateTime.UtcNow + ClockOffset; } }
        public int Subscriptions { get { lock (gate) return subscriptions.Count; } }
        public void DropSubscriptions() { lock (gate) subscriptions.Clear(); }
        public void Motion() { lock (gate) motion.Enqueue(Stamp(Clock)); }
        static string Stamp(DateTime t) { return t.ToString("yyyy-MM-ddTHH:mm:ssZ"); }

        /// <summary>The ONVIF name can't be changed.</summary>
        public bool NameIsFixed;

        /// <summary>The web API's settings, as "VideoInOptions[0].AntiFlicker"; null: not a Dahua camera.</summary>
        public Dictionary<string, string> Web = new Dictionary<string, string> {
            { "VideoInOptions[0].AntiFlicker", "0" }, { "VideoInOptions[0].Backlight", "0" }, { "VideoInOptions[0].NightOptions.AntiFlicker", "0" },
            { "VideoInOptions[0].NormalOptions.AntiFlicker", "0" }, { "VideoInOptions[1].AntiFlicker", "0" } };
        /// <summary>A table that answers OK to changes but keeps its values.</summary>
        public string WebIgnoresTable;
        /// <summary>When set, the web API wants this password for "admin", by digest.</summary>
        public string WebPassword;
        public int WebLoginFailures;

        /// <summary>False: Media2 is listed but refuses everything.</summary>
        public bool Media2Works = true;

        public Uri DeviceUri { get; private set; }

        public FakeCamera()
        {
            encoders["enc0"] = Encoder("enc0", 3840, 2160, "20", 6144, 40);
            encoders["enc1"] = Encoder("enc1", 704, 480, "15", 512, 30);
            osds.Add(Osd("osd0", "<tt:Type>DateAndTime</tt:Type><tt:DateFormat>yyyy-MM-dd</tt:DateFormat><tt:TimeFormat>HH:mm:ss</tt:TimeFormat>", "0.45", "0.92"));
            osds.Add(Osd("osd1", "<tt:Type>Plain</tt:Type><tt:FontColor><tt:Color X='255' Y='255' Z='255'/></tt:FontColor><tt:PlainText>Street-Cul</tt:PlainText>", "-0.95", "-0.85"));
            osds.Add(Osd("osd2", "<tt:Type>Plain</tt:Type><tt:PlainText>North gate</tt:PlainText>", "-0.95", "0.5"));

            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            int port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            DeviceUri = new Uri("http://localhost:" + port + "/onvif/device_service");
            listener.Prefixes.Add("http://localhost:" + port + "/");
            listener.Start();
            new Thread(Serve) { IsBackground = true }.Start();
        }

        public List<Request> Requests(string operation)
        {
            lock (gate) return requests.Where(r => r.Operation == operation).ToList();
        }
        public List<string> OsdTexts
        {
            get { lock (gate) return osds.Select(o => (string)o.Descendants(tt + "PlainText").FirstOrDefault() ?? "").ToList(); }
        }
        public XElement EncoderState(string token) { lock (gate) return new XElement(encoders[token]); }
        public List<string> Scopes { get { lock (gate) return scopes.ToList(); } }
        public string Hostname { get { lock (gate) return hostname; } }

        public void Dispose() { listener.Close(); }

        void Serve()
        {
            while (true)
            {
                HttpListenerContext context;
                try { context = listener.GetContext(); } catch (Exception) { return; }
                ThreadPool.QueueUserWorkItem(_ => { try { Answer(context); } catch (Exception) { } });
            }
        }

        void Answer(HttpListenerContext context)
        {
            if (context.Request.HttpMethod == "GET") { AnswerWeb(context); return; }
            string xml;
            using (var reader = new StreamReader(context.Request.InputStream, Encoding.UTF8)) xml = reader.ReadToEnd();
            var envelope = XDocument.Parse(xml).Root;
            var body = envelope.Elements().First(e => e.Name.LocalName == "Body").Elements().First();
            var request = new Request { Service = context.Request.Url.Segments.Last(), Operation = body.Name.LocalName, Body = body };
            if (request.Operation == "PullMessages") Thread.Sleep(40);   // a long poll, shortened
            string reply;
            string fault = NotSupported;
            lock (gate)
            {
                requests.Add(request);
                if (!Accepts(envelope, request.Operation))
                {
                    LoginFailures++;
                    fault = NotSupported.Replace("ActionNotSupported", "NotAuthorized").Replace("Optional Action Not Implemented", "Sender not Authorized");
                    reply = null;
                }
                else
                {
                bool media2 = request.Service == "media2_service";
                reply = media2 ? (Media2Works ? Media2(request) : null) : Device(request) ?? Media1(request) ?? Imaging(request) ?? Events(request, context.Request.Url.Query, ref fault);
                }
            }
            var bytes = Encoding.UTF8.GetBytes(string.Format(Envelope, reply ?? fault));
            context.Response.StatusCode = reply != null ? 200 : 500;
            context.Response.ContentType = "application/soap+xml; charset=utf-8";
            context.Response.ContentLength64 = bytes.Length;
            context.Response.OutputStream.Write(bytes, 0, bytes.Length);
            context.Response.Close();
        }

        /// <summary>Checks a WS-Security login the way cameras do: password digest, and a time near their own.</summary>
        bool Accepts(XElement envelope, string operation)
        {
            if (OnvifPassword == null || operation == "GetSystemDateAndTime" || operation == "GetServices") return true;
            Func<string, string> field = n => (string)envelope.Descendants().FirstOrDefault(e => e.Name.LocalName == n) ?? "";
            if (field("Username") != "admin") return false;
            var created = field("Created");
            using (var sha = System.Security.Cryptography.SHA1.Create())
            {
                var digest = sha.ComputeHash(Convert.FromBase64String(field("Nonce")).Concat(Encoding.UTF8.GetBytes(created + OnvifPassword)).ToArray());
                if (Convert.ToBase64String(digest) != field("Password")) return false;
            }
            return (DateTime.Parse(created, null, System.Globalization.DateTimeStyles.AdjustToUniversal) - Clock).Duration() < TimeSpan.FromMinutes(5);
        }

        const string Wsa = " xmlns:wsa='http://www.w3.org/2005/08/addressing' xmlns:wsnt='http://docs.oasis-open.org/wsn/b-2' xmlns:tev='http://www.onvif.org/ver10/events/wsdl'";

        string Events(Request r, string query, ref string fault)
        {
            var seconds = System.Text.RegularExpressions.Regex.Match(Arg(r, "InitialTerminationTime") ?? Arg(r, "TerminationTime") ?? "PT60S", "[0-9]+").Value;
            var times = "<wsnt:CurrentTime>" + Stamp(Clock) + "</wsnt:CurrentTime><wsnt:TerminationTime>" + Stamp(Clock.AddSeconds(int.Parse(seconds))) + "</wsnt:TerminationTime>";
            if (r.Operation == "CreatePullPointSubscription")
            {
                var id = "?id=" + nextSubscription++;
                subscriptions.Add(id);
                return "<tev:CreatePullPointSubscriptionResponse" + Wsa + "><tev:SubscriptionReference><wsa:Address>" + new Uri(DeviceUri, "event_service" + id) +
                    "</wsa:Address></tev:SubscriptionReference>" + times + "</tev:CreatePullPointSubscriptionResponse>";
            }
            if (r.Service != "event_service") return null;
            if (!subscriptions.Contains(query))
            {
                fault = NotSupported.Replace("ActionNotSupported", "InvalidArgVal").Replace("Optional Action Not Implemented", "The subscription does not exist");
                return null;
            }
            switch (r.Operation)
            {
                case "PullMessages":
                    var messages = motion.Select(at => "<wsnt:NotificationMessage><wsnt:Topic Dialect='x'>tns1:VideoSource/MotionAlarm</wsnt:Topic><wsnt:Message><tt:Message UtcTime='" + at +
                        "' PropertyOperation='Changed'><tt:Data><tt:SimpleItem Name='State' Value='true'/></tt:Data></tt:Message></wsnt:Message></wsnt:NotificationMessage>").ToArray();
                    motion.Clear();
                    return "<tev:PullMessagesResponse" + Wsa + ">" + times.Replace("wsnt:", "tev:") + string.Concat(messages) + "</tev:PullMessagesResponse>";
                case "Renew": return RenewWorks ? "<wsnt:RenewResponse" + Wsa + ">" + times + "</wsnt:RenewResponse>" : null;
                case "Unsubscribe": subscriptions.Remove(query); return "<wsnt:UnsubscribeResponse" + Wsa + "/>";
                default: return null;
            }
        }

        // --- the web API of Dahua-based cameras ---

        static string Md5(string s)
        {
            using (var md5 = System.Security.Cryptography.MD5.Create())
                return string.Concat(md5.ComputeHash(Encoding.UTF8.GetBytes(s)).Select(b => b.ToString("x2")).ToArray());
        }

        bool LoggedIn(HttpListenerRequest request)
        {
            var header = request.Headers["Authorization"];
            if (WebPassword == null) return true;
            if (header == null) return false;
            if (!header.StartsWith("Digest ")) throw new InvalidOperationException("the password must not be sent: " + header);
            Func<string, string> field = n => System.Text.RegularExpressions.Regex.Match(header, "[ ,]" + n + "=\"?([^\",]*)").Groups[1].Value;
            var expected = Md5(Md5("admin:cam:" + WebPassword) + ":" + field("nonce") + ":" + field("nc") + ":" + field("cnonce") + ":auth:" + Md5("GET:" + field("uri")));
            if (field("username") == "admin" && field("response") == expected) return true;
            WebLoginFailures++;
            return false;
        }

        void AnswerWeb(HttpListenerContext context)
        {
            string reply = null;
            int status = 200;
            lock (gate)
            {
                var query = Uri.UnescapeDataString(context.Request.Url.Query.TrimStart('?')).Split('&').Select(p => p.Split('=')).ToList();
                if (Web == null || context.Request.Url.AbsolutePath != "/cgi-bin/configManager.cgi") status = 404;
                else if (!LoggedIn(context.Request))
                {
                    status = 401;
                    context.Response.AddHeader("WWW-Authenticate", "Digest realm=\"cam\", qop=\"auth\", nonce=\"" + Guid.NewGuid().ToString("N") + "\", opaque=\"0\"");
                }
                else if (query[0][1] == "getConfig")
                {
                    var own = Web.Where(s => s.Key.StartsWith(query[1][1] + "[")).Select(s => "table." + s.Key + "=" + s.Value + "\r\n").ToArray();
                    if (own.Length == 0) status = 400;
                    reply = string.Concat(own);
                }
                else
                {
                    foreach (var change in query.Skip(1))
                    {
                        if (!Web.ContainsKey(change[0])) { status = 400; break; }
                        if (WebIgnoresTable == null || !change[0].StartsWith(WebIgnoresTable)) Web[change[0]] = change[1];
                    }
                    reply = "OK\r\n";
                }
            }
            var bytes = Encoding.UTF8.GetBytes(reply ?? "Error\r\n");
            context.Response.StatusCode = status;
            context.Response.ContentLength64 = bytes.Length;
            context.Response.OutputStream.Write(bytes, 0, bytes.Length);
            context.Response.Close();
        }

        static string Arg(Request r, string name) { return (string)r.Body.Descendants().FirstOrDefault(e => e.Name.LocalName == name); }

        // --- device ---

        string Device(Request r)
        {
            switch (r.Operation)
            {
                case "GetSystemDateAndTime":
                    var t = Clock;
                    var l = LocalOffset != null ? t + LocalOffset.Value : t;
                    return "<tds:GetSystemDateAndTimeResponse><tds:SystemDateAndTime><tt:DateTimeType>NTP</tt:DateTimeType><tt:DaylightSavings>false</tt:DaylightSavings>" +
                        "<tt:TimeZone><tt:TZ>" + TimeZoneText + "</tt:TZ></tt:TimeZone><tt:UTCDateTime><tt:Time><tt:Hour>" + t.Hour + "</tt:Hour><tt:Minute>" + t.Minute + "</tt:Minute><tt:Second>" + t.Second +
                        "</tt:Second></tt:Time><tt:Date><tt:Year>" + t.Year + "</tt:Year><tt:Month>" + t.Month + "</tt:Month><tt:Day>" + t.Day + "</tt:Day></tt:Date></tt:UTCDateTime>" +
                        (LocalOffset == null ? "" : "<tt:LocalDateTime><tt:Time><tt:Hour>" + l.Hour + "</tt:Hour><tt:Minute>" + l.Minute + "</tt:Minute><tt:Second>" + l.Second +
                        "</tt:Second></tt:Time><tt:Date><tt:Year>" + l.Year + "</tt:Year><tt:Month>" + l.Month + "</tt:Month><tt:Day>" + l.Day + "</tt:Day></tt:Date></tt:LocalDateTime>") +
                        "</tds:SystemDateAndTime></tds:GetSystemDateAndTimeResponse>";
                case "SetSystemDateAndTime":
                    TimeZoneText = Arg(r, "TZ");
                    return "<tds:SetSystemDateAndTimeResponse/>";
                case "GetServices":
                    return "<tds:GetServicesResponse>" + Service("ver10/device", "device_service") + Service("ver10/media", "media_service") +
                        Service("ver20/media", "media2_service") + Service("ver20/imaging", "imaging_service") + Service("ver10/events", "event_service") + "</tds:GetServicesResponse>";
                case "GetDeviceInformation":
                    return "<tds:GetDeviceInformationResponse><tds:Manufacturer>General</tds:Manufacturer><tds:Model>IPC-Color4K-T</tds:Model>" +
                        "<tds:FirmwareVersion>2.860</tds:FirmwareVersion><tds:SerialNumber>ABC123</tds:SerialNumber><tds:HardwareId>1.00</tds:HardwareId></tds:GetDeviceInformationResponse>";
                case "GetScopes":
                    return "<tds:GetScopesResponse>" + string.Concat(scopes.Select(s => "<tds:Scopes><tt:ScopeDef>" + (IsFixed(s) ? "Fixed" : "Configurable") + "</tt:ScopeDef><tt:ScopeItem>" + s + "</tt:ScopeItem></tds:Scopes>").ToArray()) + "</tds:GetScopesResponse>";
                case "SetScopes":
                    scopes = scopes.Where(IsFixed).Concat(r.Body.Elements().Select(e => e.Value)).ToList();
                    return "<tds:SetScopesResponse/>";
                case "GetUsers":
                    return "<tds:GetUsersResponse><tds:User><tt:Username>admin</tt:Username><tt:UserLevel>Administrator</tt:UserLevel></tds:User></tds:GetUsersResponse>";
                case "GetHostname":
                    return "<tds:GetHostnameResponse><tds:HostnameInformation><tt:FromDHCP>false</tt:FromDHCP><tt:Name>" + hostname + "</tt:Name></tds:HostnameInformation></tds:GetHostnameResponse>";
                case "SetHostname":
                    hostname = Arg(r, "Name");
                    return "<tds:SetHostnameResponse/>";
                case "GetNTP":
                    return "<tds:GetNTPResponse><tds:NTPInformation><tt:FromDHCP>false</tt:FromDHCP><tt:NTPManual><tt:Type>DNS</tt:Type><tt:DNSname>pool.ntp.org</tt:DNSname></tt:NTPManual></tds:NTPInformation></tds:GetNTPResponse>";
                case "GetDNS":
                    return "<tds:GetDNSResponse><tds:DNSInformation><tt:FromDHCP>false</tt:FromDHCP><tt:DNSManual><tt:Type>IPv4</tt:Type><tt:IPv4Address>8.8.8.8</tt:IPv4Address></tt:DNSManual></tds:DNSInformation></tds:GetDNSResponse>";
                case "GetNetworkInterfaces":
                    return "<tds:GetNetworkInterfacesResponse><tds:NetworkInterfaces token='eth0'><tt:Enabled>true</tt:Enabled><tt:Info><tt:Name>eth0</tt:Name><tt:HwAddress>aa:bb:cc:dd:ee:ff</tt:HwAddress></tt:Info>" +
                        "<tt:IPv4><tt:Enabled>true</tt:Enabled><tt:Config><tt:Manual><tt:Address>192.168.193.202</tt:Address><tt:PrefixLength>24</tt:PrefixLength></tt:Manual><tt:DHCP>false</tt:DHCP></tt:Config></tt:IPv4>" +
                        "</tds:NetworkInterfaces></tds:GetNetworkInterfacesResponse>";
                case "GetNetworkProtocols":
                    return "<tds:GetNetworkProtocolsResponse><tds:NetworkProtocols><tt:Name>HTTP</tt:Name><tt:Enabled>true</tt:Enabled><tt:Port>80</tt:Port></tds:NetworkProtocols></tds:GetNetworkProtocolsResponse>";
                case "GetDiscoveryMode":
                    return "<tds:GetDiscoveryModeResponse><tds:DiscoveryMode>Discoverable</tds:DiscoveryMode></tds:GetDiscoveryModeResponse>";
                default:
                    return null;
            }
        }

        bool IsFixed(string scope) { return NameIsFixed && scope.StartsWith("onvif://www.onvif.org/name/"); }

        string Service(string ns, string path)
        {
            return "<tds:Service><tds:Namespace>http://www.onvif.org/" + ns + "/wsdl</tds:Namespace><tds:XAddr>" + new Uri(DeviceUri, path) +
                "</tds:XAddr><tds:Version><tt:Major>2</tt:Major><tt:Minor>60</tt:Minor></tds:Version></tds:Service>";
        }

        // --- Media1: no H.265, so the encoder records are empty ---

        static string Profile(string element, string token, string name, string encoder)
        {
            return "<trt:" + element + " token='" + token + "' fixed='true'><tt:Name>" + name + "</tt:Name>" +
                "<tt:VideoSourceConfiguration token='vsc0'><tt:Name>vsc0</tt:Name><tt:UseCount>2</tt:UseCount><tt:SourceToken>vs0</tt:SourceToken><tt:Bounds x='0' y='0' width='3840' height='2160'/></tt:VideoSourceConfiguration>" +
                "<tt:VideoEncoderConfiguration token='" + encoder + "'><tt:Name>" + encoder + "</tt:Name><tt:UseCount>1</tt:UseCount></tt:VideoEncoderConfiguration></trt:" + element + ">";
        }

        string Media1(Request r)
        {
            switch (r.Operation)
            {
                case "GetProfiles":
                    return "<trt:GetProfilesResponse>" + Profile("Profiles", "p0", "MediaProfile_Channel1_MainStream", "enc0") + Profile("Profiles", "p1", "MediaProfile_Channel1_SubStream", "enc1") + "</trt:GetProfilesResponse>";
                case "GetProfile":
                    var main = Arg(r, "ProfileToken") == "p0";
                    return "<trt:GetProfileResponse>" + Profile("Profile", main ? "p0" : "p1", "MediaProfile", main ? "enc0" : "enc1") + "</trt:GetProfileResponse>";
                case "GetVideoSources":
                    return "<trt:GetVideoSourcesResponse><trt:VideoSources token='vs0'><tt:Framerate>30</tt:Framerate><tt:Resolution><tt:Width>3840</tt:Width><tt:Height>2160</tt:Height></tt:Resolution></trt:VideoSources></trt:GetVideoSourcesResponse>";
                case "GetVideoEncoderConfigurationOptions":
                    return "<trt:GetVideoEncoderConfigurationOptionsResponse><trt:Options><tt:QualityRange><tt:Min>1</tt:Min><tt:Max>6</tt:Max></tt:QualityRange><tt:H264>" +
                        "<tt:ResolutionsAvailable><tt:Width>1920</tt:Width><tt:Height>1080</tt:Height></tt:ResolutionsAvailable><tt:GovLengthRange><tt:Min>1</tt:Min><tt:Max>150</tt:Max></tt:GovLengthRange>" +
                        "<tt:FrameRateRange><tt:Min>1</tt:Min><tt:Max>30</tt:Max></tt:FrameRateRange><tt:EncodingIntervalRange><tt:Min>1</tt:Min><tt:Max>1</tt:Max></tt:EncodingIntervalRange><tt:H264ProfilesSupported>Main</tt:H264ProfilesSupported>" +
                        "</tt:H264></trt:Options></trt:GetVideoEncoderConfigurationOptionsResponse>";
                case "SetVideoEncoderConfiguration":
                    return "<trt:SetVideoEncoderConfigurationResponse/>";
                default:
                    return null;
            }
        }

        // --- Media2 ---

        static XElement Parse(string xml)
        {
            return XElement.Parse("<x xmlns:tt='" + tt + "' xmlns:tr2='" + tr2 + "'>" + xml + "</x>").Elements().First();
        }

        static XElement Encoder(string token, int width, int height, string fps, int kbps, int gov)
        {
            return Parse("<tr2:Configurations token='" + token + "' GovLength='" + gov + "' Profile='Main'><tt:Name>" + token + "</tt:Name><tt:UseCount>1</tt:UseCount><tt:Encoding>H265</tt:Encoding>" +
                "<tt:Resolution><tt:Width>" + width + "</tt:Width><tt:Height>" + height + "</tt:Height></tt:Resolution>" +
                "<tt:RateControl ConstantBitRate='false'><tt:FrameRateLimit>" + fps + "</tt:FrameRateLimit><tt:BitrateLimit>" + kbps + "</tt:BitrateLimit></tt:RateControl>" +
                "<tt:Multicast><tt:Address><tt:Type>IPv4</tt:Type><tt:IPv4Address>224.1.2.4</tt:IPv4Address></tt:Address><tt:Port>40000</tt:Port><tt:TTL>64</tt:TTL><tt:AutoStart>false</tt:AutoStart></tt:Multicast>" +
                "<tt:Quality>4</tt:Quality></tr2:Configurations>");
        }

        static XElement Osd(string token, string text, string x, string y)
        {
            return Parse("<tr2:OSDs token='" + token + "'><tt:VideoSourceConfigurationToken>vsc0</tt:VideoSourceConfigurationToken><tt:Type>Text</tt:Type>" +
                "<tt:Position><tt:Type>Custom</tt:Type><tt:Pos x='" + x + "' y='" + y + "'/></tt:Position><tt:TextString>" + text + "</tt:TextString></tr2:OSDs>");
        }

        string Media2(Request r)
        {
            switch (r.Operation)
            {
                case "GetVideoEncoderConfigurations":
                    var wanted = Arg(r, "ConfigurationToken");
                    return "<tr2:GetVideoEncoderConfigurationsResponse>" + string.Concat(encoders.Where(e => wanted == null || e.Key == wanted).Select(e => e.Value.ToString()).ToArray()) + "</tr2:GetVideoEncoderConfigurationsResponse>";
                case "GetVideoEncoderConfigurationOptions":
                    return "<tr2:GetVideoEncoderConfigurationOptionsResponse><tr2:Options GovLengthRange='1 150' FrameRatesSupported='30 25 20 15 10 5 1'><tt:Encoding>H265</tt:Encoding>" +
                        "<tt:QualityRange><tt:Min>1</tt:Min><tt:Max>6</tt:Max></tt:QualityRange><tt:ResolutionsAvailable><tt:Width>3840</tt:Width><tt:Height>2160</tt:Height></tt:ResolutionsAvailable>" +
                        "<tt:ResolutionsAvailable><tt:Width>2688</tt:Width><tt:Height>1520</tt:Height></tt:ResolutionsAvailable><tt:BitrateRange><tt:Min>32</tt:Min><tt:Max>16384</tt:Max></tt:BitrateRange></tr2:Options></tr2:GetVideoEncoderConfigurationOptionsResponse>";
                case "SetVideoEncoderConfiguration":
                    var config = new XElement(r.Body.Elements().First()) { Name = tr2 + "Configurations" };
                    encoders[(string)config.Attribute("token")] = config;
                    return "<tr2:SetVideoEncoderConfigurationResponse/>";
                case "GetOSDs":
                    return "<tr2:GetOSDsResponse>" + string.Concat(osds.Select(o => o.ToString()).ToArray()) + "</tr2:GetOSDsResponse>";
                case "GetOSDOptions":
                    return "<tr2:GetOSDOptionsResponse><tr2:OSDOptions><tt:MaximumNumberOfOSDs Total='5' PlainText='4' DateAndTime='1'/><tt:Type>Text</tt:Type><tt:PositionOption>Custom</tt:PositionOption>" +
                        "<tt:TextOption><tt:Type>Plain</tt:Type><tt:Type>DateAndTime</tt:Type></tt:TextOption></tr2:OSDOptions></tr2:GetOSDOptionsResponse>";
                case "SetOSD":
                    var changed = new XElement(r.Body.Elements().First()) { Name = tr2 + "OSDs" };
                    int i = osds.FindIndex(o => (string)o.Attribute("token") == (string)changed.Attribute("token"));
                    if (i < 0) return null;
                    osds[i] = changed;
                    return "<tr2:SetOSDResponse/>";
                case "CreateOSD":
                    var added = new XElement(r.Body.Elements().First()) { Name = tr2 + "OSDs" };
                    added.SetAttributeValue("token", "osd" + nextOsd);
                    osds.Add(added);
                    return "<tr2:CreateOSDResponse><tr2:OSDToken>osd" + nextOsd++ + "</tr2:OSDToken></tr2:CreateOSDResponse>";
                case "DeleteOSD":
                    return osds.RemoveAll(o => (string)o.Attribute("token") == Arg(r, "OSDToken")) > 0 ? "<tr2:DeleteOSDResponse/>" : null;
                default:
                    return null;
            }
        }

        // --- imaging ---

        string Imaging(Request r)
        {
            switch (r.Operation)
            {
                case "GetImagingSettings":
                    return "<timg:GetImagingSettingsResponse><timg:ImagingSettings><tt:Brightness>50</tt:Brightness><tt:ColorSaturation>50</tt:ColorSaturation><tt:Contrast>50</tt:Contrast><tt:IrCutFilter>AUTO</tt:IrCutFilter><tt:Sharpness>50</tt:Sharpness></timg:ImagingSettings></timg:GetImagingSettingsResponse>";
                case "GetOptions":
                    return "<timg:GetOptionsResponse><timg:ImagingOptions><tt:Brightness><tt:Min>0</tt:Min><tt:Max>100</tt:Max></tt:Brightness><tt:IrCutFilterModes>ON</tt:IrCutFilterModes><tt:IrCutFilterModes>OFF</tt:IrCutFilterModes><tt:IrCutFilterModes>AUTO</tt:IrCutFilterModes></timg:ImagingOptions></timg:GetOptionsResponse>";
                default:
                    return null;
            }
        }
    }
}
