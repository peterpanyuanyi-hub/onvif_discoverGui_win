using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.Threading;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Xml;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.ObjectModel;
using System.Collections.ObjectModel;

namespace OnvifDiscoverGui;

public partial class MainWindow : Window
{
    CancellationTokenSource? _cts;
    ObservableCollection<LogItem> _logLines = new();
    static Action<LogItem>? _logSink;
    public class LogItem
    {
        public DateTime Time { get; set; }
        public string Tag { get; set; } = string.Empty;
        public string Ip { get; set; } = string.Empty;
        public string Line { get; set; } = string.Empty;
        public string TimeStr => Time.ToString("HH:mm:ss.fff");
        public string Header => $"[{TimeStr}] [{Tag}] {Ip} {Line}";
    }
    public MainWindow()
    {
        InitializeComponent();
        DiscoverBtn.Click += OnDiscover;
        this.FindControl<Button>("SearchCancelBtn").Click += (s,e)=>{ this.FindControl<TextBox>("SearchBox").Text = string.Empty; ApplyFilter(); };
        this.FindControl<Button>("OpenLogBtn").Click += (s,e)=> OpenLogDir();
        var clearBtn = this.FindControl<Button>("ClearLogBtn"); if (clearBtn!=null) clearBtn.Click += (s,e)=> _logLines.Clear();
        var sb = this.FindControl<TextBox>("SearchBox");
        sb.PropertyChanged += (s,e)=>{ if (e.Property.Name=="Text") ApplyFilter(); };
        var mOpen = this.FindControl<MenuItem>("OpenBrowserMenu"); if (mOpen!=null) mOpen.Click += (s,e)=> OpenSelectedInBrowser();
        var mCopy = this.FindControl<MenuItem>("CopyUrlMenu"); if (mCopy!=null) mCopy.Click += (s,e)=> CopySelectedUrl();
        var mExp = this.FindControl<MenuItem>("ExportCsvMenu"); if (mExp!=null) mExp.Click += (s,e)=> ExportCsv();
        try
        {
            var brand = this.FindControl<TextBlock>("BrandTitle");
            if (brand!=null) brand.Text = $"ONVIF 设备发现 · {VersionInfo.Version}";
            var logo = this.FindControl<Image>("AppLogo");
            if (logo!=null)
            {
                try
                {
                    var p = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "app.png");
                    if (!System.IO.File.Exists(p)) p = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
                    if (System.IO.File.Exists(p))
                    {
                        using var s = System.IO.File.OpenRead(p);
                        logo.Source = new Avalonia.Media.Imaging.Bitmap(s);
                    }
                }
                catch {}
            }
            var combo = this.FindControl<ComboBox>("IfaceBox");
            if (combo!=null)
            {
                var items = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                    .Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up)
                    .SelectMany(n => n.GetIPProperties().UnicastAddresses.Where(a => a.Address.AddressFamily==AddressFamily.InterNetwork).Select(a => a.Address.ToString()))
                    .Where(ip => !ip.StartsWith("169.254.")).Distinct().ToList();
                items.Insert(0, "auto");
                combo.ItemsSource = items;
                combo.SelectedIndex = 0;
            }
        } catch {}

        var logList = this.FindControl<ListBox>("LogList");
        if (logList!=null) logList.ItemsSource = _logLines;
        _logSink = (item) => Dispatcher.UIThread.Post(() =>
        {
            _logLines.Add(item);
            if (_logLines.Count > 1000) _logLines.RemoveAt(0);
            try { logList?.ScrollIntoView(item); } catch {}
        });
    }

    public class DeviceItem
    {
        public string IP { get; set; } = string.Empty;
        public string? Name { get; set; }
        public string? Firmware { get; set; }
        public string? Address { get; set; }
        public string? Location { get; set; }
        public string? Model { get; set; }
        public string? RtspUrl { get; set; }
        public string? DeviceServiceURL { get; set; }
    }
    List<DeviceItem> allItems = new();

    async void OnDiscover(object? sender, RoutedEventArgs e)
    {
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var ifaceSel = this.FindControl<ComboBox>("IfaceBox")?.SelectedItem as string;
        var iface = string.IsNullOrWhiteSpace(ifaceSel) || ifaceSel=="auto" ? AutoSelectInterface() : ifaceSel;
        int timeout = ParseIntOrDefault(this.FindControl<TextBox>("TimeoutBox")?.Text, 10);
        int retries = ParseIntOrDefault(this.FindControl<TextBox>("RetriesBox")?.Text, 5);
        int ttl = ParseIntOrDefault(this.FindControl<TextBox>("TtlBox")?.Text, 4);
        bool debug = this.FindControl<CheckBox>("DebugCheck")?.IsChecked ?? false;
        bool saveRaw = this.FindControl<CheckBox>("SaveRawCheck")?.IsChecked ?? false;
        SetStatus($"Searching iface={(iface??"auto")} timeout={timeout}s retries={retries} ttl={ttl}...");
        SetBusy(true);
        var btnSearch = this.FindControl<Button>("DiscoverBtn");
        if (btnSearch!=null) btnSearch.IsEnabled = false;
        try
        {
            var results = await DiscoverMultiAsync(timeout, retries, ttl, debug, saveRaw, _cts.Token);
            allItems = results
                .Where(d => !string.IsNullOrWhiteSpace(d.DeviceServiceURL) && d.DeviceServiceURL!.Contains("/onvif/device_service", StringComparison.OrdinalIgnoreCase))
                .Select(d =>
                {
                    var svc = d.DeviceServiceURL!;
                    var info = OnvifInfo(svc);
                    return new DeviceItem{ IP=d.IP, Name=d.Name, Address=d.Address, Location=d.Location, DeviceServiceURL=svc, Model=info.model, RtspUrl=BuildRtsp(d.IP) };
                }).ToList();
            ApplyFilter();
            SetStatus($"Found {allItems.Count} device(s)");
        }
        catch (OperationCanceledException) { SetStatus("Search canceled"); }
        catch { SetStatus("Search failed"); }
        finally { SetBusy(false); }
        var btnSearch2 = this.FindControl<Button>("DiscoverBtn");
        if (btnSearch2!=null) btnSearch2.IsEnabled = true;
    }

    

    void ApplyFilter()
    {
        var q = this.FindControl<TextBox>("SearchBox").Text?.Trim() ?? string.Empty;
        var tokens = (string.IsNullOrWhiteSpace(q) ? Array.Empty<string>() : q.Split(new[]{'\t','\n','\r',' '}, StringSplitOptions.RemoveEmptyEntries))
            .Select(t => t.ToLowerInvariant()).ToArray();
        IEnumerable<DeviceItem> view = allItems;
        if (tokens.Length > 0)
        {
            view = view.Where(x =>
            {
                var fields = new[]{ x.Name, x.Location, x.Address, x.IP, x.DeviceServiceURL, x.Model, x.RtspUrl }
                    .Select(s => (s ?? "").ToLowerInvariant()).ToArray();
                return tokens.All(t => fields.Any(f => f.Contains(t)));
            });
        }
        var list = view.ToList();
        this.FindControl<ListBox>("DeviceList").ItemsSource = list;
        var mt = this.FindControl<TextBlock>("MatchText"); if (mt!=null) mt.Text = $"匹配 {list.Count} / {allItems.Count}";
    }

    record Device(string IP, string? Name, string? Address, string? Location, string? DeviceServiceURL);

    static string BuildProbe(string messageId) => $"""
<?xml version="1.0" encoding="UTF-8"?>
<e:Envelope xmlns:e="http://www.w3.org/2003/05/soap-envelope" xmlns:w="http://schemas.xmlsoap.org/ws/2004/08/addressing" xmlns:d="http://schemas.xmlsoap.org/ws/2005/04/discovery" xmlns:dn="http://www.onvif.org/ver10/network/wsdl">
  <e:Header>
    <w:MessageID>{messageId}</w:MessageID>
    <w:To>urn:schemas-xmlsoap-org:ws:2005:04:discovery</w:To>
    <w:Action>http://schemas.xmlsoap.org/ws/2005/04/discovery/Probe</w:Action>
    <d:AppSequence InstanceId="1" MessageNumber="1" />
  </e:Header>
  <e:Body>
    <d:Probe>
      <d:Types>dn:NetworkVideoTransmitter</d:Types>
    </d:Probe>
  </e:Body>
</e:Envelope>
""";

    static string BuildProbeW3(string messageId) => $"""
<?xml version="1.0" encoding="UTF-8"?>
<e:Envelope xmlns:e="http://www.w3.org/2003/05/soap-envelope" xmlns:w="http://www.w3.org/2005/08/addressing" xmlns:d="http://schemas.xmlsoap.org/ws/2005/04/discovery" xmlns:dn="http://www.onvif.org/ver10/network/wsdl">
  <e:Header>
    <w:MessageID>{messageId}</w:MessageID>
    <w:To>urn:schemas-xmlsoap-org:ws:2005:04:discovery</w:To>
    <w:Action>http://schemas.xmlsoap.org/ws/2005/04/discovery/Probe</w:Action>
    <d:AppSequence InstanceId="1" MessageNumber="1" />
  </e:Header>
  <e:Body>
    <d:Probe>
      <d:Types>dn:NetworkVideoTransmitter</d:Types>
    </d:Probe>
  </e:Body>
</e:Envelope>
""";

    static string BuildProbeSoap11(string messageId) => $"""
<?xml version="1.0" encoding="UTF-8"?>
<soap:Envelope xmlns:soap="http://schemas.xmlsoap.org/soap/envelope/" xmlns:w="http://schemas.xmlsoap.org/ws/2004/08/addressing" xmlns:d="http://schemas.xmlsoap.org/ws/2005/04/discovery" xmlns:dn="http://www.onvif.org/ver10/network/wsdl">
  <soap:Header>
    <w:MessageID>{messageId}</w:MessageID>
    <w:To>urn:schemas-xmlsoap-org:ws:2005:04:discovery</w:To>
    <w:Action>http://schemas.xmlsoap.org/ws/2005/04/discovery/Probe</w:Action>
    <d:AppSequence InstanceId="1" MessageNumber="1" />
  </soap:Header>
  <soap:Body>
    <d:Probe>
      <d:Types>dn:NetworkVideoTransmitter</d:Types>
    </d:Probe>
  </soap:Body>
</soap:Envelope>
""";

    static string BuildProbeNoTypes(string messageId) => $"""
<?xml version="1.0" encoding="UTF-8"?>
<e:Envelope xmlns:e="http://www.w3.org/2003/05/soap-envelope" xmlns:w="http://schemas.xmlsoap.org/ws/2004/08/addressing" xmlns:d="http://schemas.xmlsoap.org/ws/2005/04/discovery">
  <e:Header>
    <w:MessageID>{messageId}</w:MessageID>
    <w:To>urn:schemas-xmlsoap-org:ws:2005:04:discovery</w:To>
    <w:Action>http://schemas.xmlsoap.org/ws/2005/04/discovery/Probe</w:Action>
    <d:AppSequence InstanceId="1" MessageNumber="1" />
  </e:Header>
  <e:Body>
    <d:Probe>
    </d:Probe>
  </e:Body>
</e:Envelope>
""";

    static string BuildProbeTds(string messageId) => $"""
<?xml version="1.0" encoding="UTF-8"?>
<e:Envelope xmlns:e="http://www.w3.org/2003/05/soap-envelope" xmlns:w="http://schemas.xmlsoap.org/ws/2004/08/addressing" xmlns:d="http://schemas.xmlsoap.org/ws/2005/04/discovery" xmlns:tds="http://www.onvif.org/ver10/device/wsdl">
  <e:Header>
    <w:MessageID>{messageId}</w:MessageID>
    <w:To>urn:schemas-xmlsoap-org:ws:2005:04:discovery</w:To>
    <w:Action>http://schemas.xmlsoap.org/ws/2005/04/discovery/Probe</w:Action>
    <d:AppSequence InstanceId="1" MessageNumber="1" />
  </e:Header>
  <e:Body>
    <d:Probe>
      <d:Types>tds:Device</d:Types>
    </d:Probe>
  </e:Body>
</e:Envelope>
""";

    static async Task<List<Device>> DiscoverAsync(int timeoutSec, int retries, int ttl, string? iface, bool debug, bool saveRaw, CancellationToken ct)
    {
        var unique = new Dictionary<string, Device>();
        for (int i=0;i<retries && !ct.IsCancellationRequested;i++)
        {
            using var client = CreateUdpClient(iface, ttl);
            using var recvClient = CreateGroupUdpClient(iface);
            var endpoint = new IPEndPoint(IPAddress.Parse("239.255.255.250"), 3702);
            var probes = new[]{
                BuildProbe($"urn:uuid:{Guid.NewGuid()}"),
                BuildProbeW3($"urn:uuid:{Guid.NewGuid()}"),
                BuildProbeSoap11($"urn:uuid:{Guid.NewGuid()}"),
                BuildProbeNoTypes($"urn:uuid:{Guid.NewGuid()}"),
                BuildProbeTds($"urn:uuid:{Guid.NewGuid()}")
            };
            foreach (var p in probes)
            {
                var bytes = Encoding.UTF8.GetBytes(p);
                try { client.Send(bytes, bytes.Length, endpoint); } catch { }
                if (debug) AppendLog($"[send] to {endpoint.Address}:{endpoint.Port} iface={(iface??"auto")}");
            }
            var deadline = DateTime.UtcNow.AddSeconds(timeoutSec);
            while (DateTime.UtcNow < deadline && !ct.IsCancellationRequested)
            {
                try
                {
                    var uniRes = await ReceiveWithTimeout(client.ReceiveAsync(ct), 400, ct);
                    if (uniRes != null)
                    {
                        var xml = Encoding.UTF8.GetString(uniRes.Value.Buffer);
                        AppendXmlUI("unicast", uniRes.Value.RemoteEndPoint.Address.ToString(), xml);
                        if (debug) AppendLog($"[unicast] {uniRes.Value.RemoteEndPoint.Address} {Short(xml)}");
                        if (saveRaw) SaveRaw("unicast", xml);
                        foreach (var d in ParseResponse(xml, uniRes.Value.RemoteEndPoint.Address.ToString()))
                        {
                            var key = $"{d.IP}|{d.DeviceServiceURL}";
                            if (!unique.ContainsKey(key)) unique[key] = d;
                        }
                    }
                }
                catch (Exception ex) { if (debug) AppendLog("[recv-ex-unicast] "+ex.Message); }
                try
                {
                    var mcRes = await ReceiveWithTimeout(recvClient.ReceiveAsync(ct), 400, ct);
                    if (mcRes != null)
                    {
                        var xml2 = Encoding.UTF8.GetString(mcRes.Value.Buffer);
                        AppendXmlUI("multicast", mcRes.Value.RemoteEndPoint.Address.ToString(), xml2);
                        if (debug) AppendLog($"[multicast] {mcRes.Value.RemoteEndPoint.Address} {Short(xml2)}");
                        if (saveRaw) SaveRaw("multicast", xml2);
                        foreach (var d in ParseResponse(xml2, mcRes.Value.RemoteEndPoint.Address.ToString()))
                        {
                            var key = $"{d.IP}|{d.DeviceServiceURL}";
                            if (!unique.ContainsKey(key)) unique[key] = d;
                        }
                    }
                }
                catch (Exception ex) { if (debug) AppendLog("[recv-ex-mcast] "+ex.Message); }
                await Task.Delay(30, ct);
            }
        }
        return unique.Values.ToList();
    }

    static async Task<List<Device>> DiscoverMultiAsync(int timeoutSec, int retries, int ttl, bool debug, bool saveRaw, CancellationToken ct)
    {
        var nics = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up)
            .Where(n => n.NetworkInterfaceType != System.Net.NetworkInformation.NetworkInterfaceType.Loopback);
        var tasks = new List<Task<List<Device>>>();
        foreach (var nic in nics)
        {
            var ipv4 = nic.GetIPProperties().UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork);
            if (ipv4 != null && !ipv4.Address.ToString().StartsWith("169.254."))
            {
                tasks.Add(DiscoverAsync(timeoutSec, retries, ttl, ipv4.Address.ToString(), debug, saveRaw, ct));
            }
        }
        if (tasks.Count == 0) tasks.Add(DiscoverAsync(timeoutSec, retries, ttl, null, debug, saveRaw, ct));
        var results = await Task.WhenAll(tasks);
        return results.SelectMany(r => r).GroupBy(d => d.IP+"|"+(d.DeviceServiceURL??""))
            .Select(g => g.First()).ToList();
    }

    static UdpClient CreateUdpClient(string? iface, int ttl)
    {
        UdpClient client;
        if (!string.IsNullOrWhiteSpace(iface))
        {
            var localIp = IPAddress.Parse(iface);
            var localEp = new IPEndPoint(localIp, 0);
            client = new UdpClient(AddressFamily.InterNetwork);
            try { client.Client.Bind(localEp); } catch {}
            try { client.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, localIp.GetAddressBytes()); } catch {}
        }
        else client = new UdpClient(AddressFamily.InterNetwork);
        client.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, ttl);
        client.Client.ReceiveTimeout = 500;
        return client;
    }

    static UdpClient CreateGroupUdpClient(string? iface)
    {
        var mcast = IPAddress.Parse("239.255.255.250");
        UdpClient client;
        if (!string.IsNullOrWhiteSpace(iface))
        {
            var localIp = IPAddress.Parse(iface);
            var localEp = new IPEndPoint(localIp, 3702);
            client = new UdpClient(AddressFamily.InterNetwork);
            try { client.ExclusiveAddressUse = false; } catch { }
            try { client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true); } catch { }
            try { client.Client.Bind(localEp); } catch { }
            try { client.JoinMulticastGroup(mcast, localIp); } catch { }
        }
        else
        {
            client = new UdpClient(AddressFamily.InterNetwork);
            var anyEp = new IPEndPoint(IPAddress.Any, 3702);
            try { client.ExclusiveAddressUse = false; } catch { }
            try { client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true); } catch { }
            try { client.Client.Bind(anyEp); } catch { }
            try { client.JoinMulticastGroup(mcast); } catch { }
        }
        client.Client.ReceiveTimeout = 500;
        return client;
    }

    static async Task<UdpReceiveResult?> ReceiveWithTimeout(ValueTask<UdpReceiveResult> vt, int timeoutMs, CancellationToken ct)
    {
        try
        {
            var t = vt.AsTask();
            var done = await Task.WhenAny(t, Task.Delay(timeoutMs, ct));
            if (done == t) return t.Result;
        }
        catch (OperationCanceledException) { }
        catch (Exception) { }
        return null;
    }

    static string? AutoSelectInterface()
    {
        try
        {
            var nics = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up)
                .Where(n => n.NetworkInterfaceType != System.Net.NetworkInformation.NetworkInterfaceType.Loopback);
            foreach (var nic in nics)
            {
                var props = nic.GetIPProperties();
                var ipv4 = props.UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork);
                if (ipv4 != null)
                {
                    var ip = ipv4.Address.ToString();
                    if (!ip.StartsWith("169.254.")) return ip; // skip APIPA
                }
            }
        } catch {}
        return null;
    }

    static int ParseIntOrDefault(string? text, int def)
    {
        if (int.TryParse(text, out var v) && v>0) return v;
        return def;
    }

    void SetStatus(string msg)
    {
        var t = this.FindControl<TextBlock>("StatusText");
        if (t!=null) t.Text = msg;
    }

    void SetBusy(bool busy)
    {
        var btn = this.FindControl<Button>("DiscoverBtn");
        if (btn!=null) btn.IsEnabled = !busy;
    }

    static string Short(string s)
    {
        s = s.Replace("\r"," ").Replace("\n"," ");
        return s.Length>160 ? s.Substring(0,160)+"..." : s;
    }

    static string LogDir()
    {
        var baseDir = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var d = System.IO.Path.Combine(baseDir, "OnvifDiscoverLogs");
        try { System.IO.Directory.CreateDirectory(d); } catch {}
        return d;
    }

    static void AppendLog(string line)
    {
        try
        {
            var p = System.IO.Path.Combine(LogDir(), "discover.log");
            System.IO.File.AppendAllText(p, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ")+line+Environment.NewLine);
        }
        catch {}
        try { _logSink?.Invoke(new LogItem{ Time=DateTime.Now, Tag="log", Ip="", Line=line }); } catch {}
    }

    static void OpenLogDir()
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo{ FileName = LogDir(), UseShellExecute = true }); } catch {}
    }

    static void SaveRaw(string tag, string xml)
    {
        try
        {
            var p = System.IO.Path.Combine(LogDir(), $"raw_{tag}_{DateTime.Now:HHmmssfff}.xml");
            System.IO.File.WriteAllText(p, xml);
        }
        catch {}
    }

    static void AppendXmlUI(string tag, string ip, string xml)
    {
        var header = Short(xml);
        _logSink?.Invoke(new LogItem{ Time=DateTime.Now, Tag=tag, Ip=ip, Line=header });
    }

    void OpenSelectedInBrowser()
    {
        var item = this.FindControl<ListBox>("DeviceList")?.SelectedItem as DeviceItem;
        if (item==null) return;
        var url = "http://" + (item.Address ?? item.IP);
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo{ FileName=url, UseShellExecute=true }); } catch {}
    }

    void CopySelectedUrl()
    {
        var item = this.FindControl<ListBox>("DeviceList")?.SelectedItem as DeviceItem;
        var s = item?.DeviceServiceURL;
        if (!string.IsNullOrWhiteSpace(s)) TopLevel.GetTopLevel(this)?.Clipboard?.SetTextAsync(s);
    }

    void ExportCsv()
    {
        try
        {
            var path = System.IO.Path.Combine(LogDir(), $"devices_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
            var lines = new List<string>{"Name,IP,Address,Location,DeviceServiceURL"};
            foreach (var d in (this.FindControl<ListBox>("DeviceList")?.ItemsSource as IEnumerable<DeviceItem>) ?? Enumerable.Empty<DeviceItem>())
                lines.Add($"{Escape(d.Name)},{Escape(d.IP)},{Escape(d.Address)},{Escape(d.Location)},{Escape(d.DeviceServiceURL)}");
            System.IO.File.WriteAllLines(path, lines);
        }
        catch {}
    }

    static string Escape(string? s)
    {
        s = s ?? "";
        if (s.Contains(",") || s.Contains("\"")) s = "\"" + s.Replace("\"","\"\"") + "\"";
        return s;
    }

    static IEnumerable<Device> ParseResponse(string xmlText, string remoteIp)
    {
        var list = new List<Device>();
        try
        {
            var doc = new XmlDocument();
            doc.LoadXml(xmlText);
            var probeMatches = doc.SelectNodes("//*[local-name()='ProbeMatch']");
            var hellos = doc.SelectNodes("//*[local-name()='Hello']");
            AppendLog($"[parse] ProbeMatch={probeMatches?.Count ?? 0} Hello={hellos?.Count ?? 0}");

            if (probeMatches != null)
            {
                foreach (XmlNode m in probeMatches)
                {
                    string? xaddrsText = SelectSingleText(m, "XAddrs");
                    string? scopesText = SelectSingleText(m, "Scopes");
                    string? typesText = SelectSingleText(m, "Types");
                    string? name = null;
                    string? location = null;
                    if (!string.IsNullOrWhiteSpace(scopesText))
                    {
                        foreach (var s in scopesText.Split(new[]{'\t','\n','\r',' '}, StringSplitOptions.RemoveEmptyEntries))
                        {
                            if (s.StartsWith("onvif://www.onvif.org/name/", StringComparison.OrdinalIgnoreCase))
                                name = Uri.UnescapeDataString(s.Substring("onvif://www.onvif.org/name/".Length));
                            else if (s.StartsWith("onvif://www.onvif.org/location/", StringComparison.OrdinalIgnoreCase))
                                location = Uri.UnescapeDataString(s.Substring("onvif://www.onvif.org/location/".Length));
                        }
                    }
                    string? deviceService = null;
                    string? ipHost = null;
                    if (!string.IsNullOrWhiteSpace(xaddrsText))
                    {
                        foreach (var x in xaddrsText.Split(new[]{'\t','\n','\r',' '}, StringSplitOptions.RemoveEmptyEntries))
                        { 
                            if (x.Contains("/onvif/device_service")) { deviceService = x; }
                            deviceService ??= x;
                            try { var u = new Uri(x); if (string.IsNullOrWhiteSpace(ipHost)) ipHost = u.Host; } catch {}
                            if (deviceService != null && deviceService.Contains("/onvif/device_service")) break;
                        }
                    }
                    var ip = ipHost ?? remoteIp;
                    if (IsOnvif(typesText, scopesText, deviceService) && deviceService != null && deviceService.Contains("/onvif/device_service"))
                        list.Add(new Device(ip, name, ip, location, deviceService));
                }
            }

            if (list.Count == 0 && hellos != null)
            {
                foreach (XmlNode h in hellos)
                {
                    string? xaddrsText = SelectSingleText(h, "XAddrs");
                    string? scopesText = SelectSingleText(h, "Scopes");
                    string? typesText = SelectSingleText(h, "Types");
                    string? address = SelectSingleText(h, "Address") ?? remoteIp;
                    string? name = null; string? location = null;
                    if (!string.IsNullOrWhiteSpace(scopesText))
                    {
                        foreach (var s in scopesText.Split(new[]{'\t','\n','\r',' '}, StringSplitOptions.RemoveEmptyEntries))
                        {
                            if (s.StartsWith("onvif://www.onvif.org/name/", StringComparison.OrdinalIgnoreCase))
                                name = Uri.UnescapeDataString(s.Substring("onvif://www.onvif.org/name/".Length));
                            else if (s.StartsWith("onvif://www.onvif.org/location/", StringComparison.OrdinalIgnoreCase))
                                location = Uri.UnescapeDataString(s.Substring("onvif://www.onvif.org/location/".Length));
                        }
                    }
                    string? deviceService = null;
                    string? ipHost = null;
                    if (!string.IsNullOrWhiteSpace(xaddrsText))
                    {
                        foreach (var x in xaddrsText.Split(new[]{'\t','\n','\r',' '}, StringSplitOptions.RemoveEmptyEntries))
                        { 
                            if (x.Contains("/onvif/device_service")) { deviceService = x; }
                            deviceService ??= x;
                            try { var u = new Uri(x); if (string.IsNullOrWhiteSpace(ipHost)) ipHost = u.Host; } catch {}
                            if (deviceService != null && deviceService.Contains("/onvif/device_service")) break;
                        }
                    }
                    var ip = ipHost ?? address ?? remoteIp;
                    if (IsOnvif(typesText, scopesText, deviceService) && deviceService != null && deviceService.Contains("/onvif/device_service"))
                        list.Add(new Device(ip, name, address, location, deviceService));
                }
            }
        }
        catch (Exception ex) { AppendLog("[parse-ex] "+ex.Message); }
        return list;
    }

    static string? SelectSingleText(XmlNode parent, string localName)
    {
        try
        {
            var n = parent.SelectSingleNode($".//*[local-name()='{localName}']");
            return n?.InnerText;
        }
        catch { return null; }
    }

    static (string? model, string? rtsp) OnvifInfo(string deviceServiceUrl)
    {
        string? model = null;
        string? rtsp = null;
        try
        {
            var uri = new Uri(deviceServiceUrl);
            var host = uri.Host;
            model = TryGetModelFromScopes(deviceServiceUrl) ?? host;
            rtsp = $"rtsp://{host}/live1";
        }
        catch {}
        return (model, rtsp);
    }

    static string? TryGetModelFromScopes(string deviceServiceUrl)
    {
        try
        {
            // Heuristic: some vendors expose model in query or path, e.g., .../device_service?model=ABC
            var u = new Uri(deviceServiceUrl);
            var q = u.Query ?? string.Empty;
            var kvs = q.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries);
            foreach (var kv in kvs)
            {
                var parts = kv.Split('=', 2);
                if (parts.Length==2 && parts[0].Equals("model", StringComparison.OrdinalIgnoreCase))
                {
                    return Uri.UnescapeDataString(parts[1]);
                }
            }
            var segs = u.Segments.Select(s => s.Trim('/')).Where(s => !string.IsNullOrWhiteSpace(s)).ToArray();
            foreach (var s in segs)
            {
                if (s.StartsWith("model-", StringComparison.OrdinalIgnoreCase)) return s.Substring(6);
            }
        }
        catch {}
        return null;
    }

    static string BuildRtsp(string ip)
    {
        return $"rtsp://{ip}/live1";
    }

    static bool IsOnvif(string? types, string? scopes, string? deviceService)
    {
        if (!string.IsNullOrWhiteSpace(deviceService) && deviceService.Contains("/onvif/device_service", StringComparison.OrdinalIgnoreCase)) return true;
        if (!string.IsNullOrWhiteSpace(types) && (types.Contains("NetworkVideoTransmitter", StringComparison.OrdinalIgnoreCase) || types.Contains("tds:Device", StringComparison.OrdinalIgnoreCase))) return true;
        if (!string.IsNullOrWhiteSpace(scopes) && scopes.IndexOf("onvif://www.onvif.org", StringComparison.OrdinalIgnoreCase) >= 0) return true;
        return false;
    }
}
