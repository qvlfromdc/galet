using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.Win32.SafeHandles;

namespace Galet
{
    // ===================================================================== Batteries (casque, manette, souris…)

    /// <summary>Niveau de batterie des appareils Bluetooth connectés, en anneaux façon iPhone.
    /// Windows donne le niveau des casques et des appareils Bluetooth LE ; les manettes PlayStation sont lues directement.</summary>
    class DevicesWidget : Widget
    {
        public override string Id { get { return "devices"; } }
        public override double H { get { return 150; } }
        StackPanel rings;
        TextBlock empty;
        DateTime next = DateTime.MinValue;
        bool busy;
        string shown;

        protected override FrameworkElement Build()
        {
            var sp = new StackPanel();
            var head = new StackPanel { Orientation = Orientation.Horizontal };
            head.Children.Add(new TextBlock { Text = "", FontFamily = Icons, FontSize = 13, Foreground = Sub, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 7, 0) });
            head.Children.Add(Text("Batteries", 14, Sub, FontWeights.SemiBold));
            sp.Children.Add(head);
            rings = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
            sp.Children.Add(rings);
            empty = Text("Aucun appareil Bluetooth connecté", 13.5, Sub, FontWeights.Normal);
            empty.Margin = new Thickness(0, 26, 0, 0);
            empty.Visibility = Visibility.Collapsed;
            sp.Children.Add(empty);
            return sp;
        }

        public override void Tick()
        {
            if (busy || DateTime.Now < next) return;
            next = DateTime.Now.AddSeconds(20);
            busy = true;
            Task.Run(() => { try { return Batteries.Read(); } catch (Exception ex) { Log.Write("Batteries : " + ex.Message); return new List<Batteries.Device>(); } })
                .ContinueWith(t => { busy = false; Show(t.Result); }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        void Show(List<Batteries.Device> list)
        {
            string key = string.Join(";", list.Select(d => d.Name + d.Percent + d.Charging));
            if (key == shown) return;
            shown = key;
            rings.Children.Clear();
            empty.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (list.Count == 1)
            {
                // Un seul appareil : l'anneau, et son nom en entier à côté.
                var d = list[0];
                var ring = Ring(d);
                var col = (StackPanel)ring;
                col.Children.RemoveRange(1, col.Children.Count - 1);
                rings.Children.Add(ring);
                var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
                var n = Text(System.Text.RegularExpressions.Regex.Replace(d.Name ?? "", @"\s*\((BT|LE)\)\s*", " ").Trim(), 14, Ink, FontWeights.SemiBold); n.MaxWidth = 170;
                info.Children.Add(n);
                var p = new StackPanel { Orientation = Orientation.Horizontal };
                p.Children.Add(new TextBlock { Text = d.Percent >= 0 ? d.Percent.ToString() : "—", FontFamily = Display, FontSize = 30, FontWeight = FontWeights.Light, Foreground = Ink });
                if (d.Percent >= 0) p.Children.Add(new TextBlock { Text = "%", FontSize = 14, Foreground = Sub, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(3, 0, 0, 7) });
                if (d.Charging)
                {
                    var green = new SolidColorBrush(Color.FromRgb(52, 199, 89));
                    p.Children.Add(new TextBlock { Text = "", FontFamily = Icons, FontSize = 12, Foreground = green, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(8, 0, 3, 9) });
                    p.Children.Add(new TextBlock { Text = "En charge", FontSize = 12, Foreground = green, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 8) });
                }
                info.Children.Add(p);
                rings.Children.Add(info);
                return;
            }
            foreach (var d in list.Take(4)) rings.Children.Add(Ring(d));
        }

        FrameworkElement Ring(Batteries.Device d)
        {
            const double size = 54, thick = 5;
            var col = new StackPanel { Width = 65, ToolTip = d.Name + (d.Percent >= 0 ? " — " + d.Percent + " %" : "") };
            var g = new Grid { Width = size, Height = size, HorizontalAlignment = HorizontalAlignment.Center };
            g.Children.Add(new Ellipse { Stroke = Track, StrokeThickness = thick });
            Brush color = d.Charging ? new SolidColorBrush(Color.FromRgb(52, 199, 89))
                : d.Percent >= 0 && d.Percent <= 20 ? new SolidColorBrush(Color.FromRgb(255, 69, 58)) : Accent;
            if (d.Percent >= 100) g.Children.Add(new Ellipse { Stroke = color, StrokeThickness = thick });
            else if (d.Percent > 0)
            {
                double r = (size - thick) / 2, c = size / 2, a = d.Percent / 100.0 * 2 * Math.PI;
                var fig = new PathFigure { StartPoint = new Point(c, c - r) };
                fig.Segments.Add(new ArcSegment(new Point(c + r * Math.Sin(a), c - r * Math.Cos(a)), new Size(r, r), 0, d.Percent > 50, SweepDirection.Clockwise, true));
                var geo = new PathGeometry(); geo.Figures.Add(fig);
                g.Children.Add(new System.Windows.Shapes.Path { Data = geo, Stroke = color, StrokeThickness = thick, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
            }
            g.Children.Add(new TextBlock { Text = d.Glyph, FontFamily = Icons, FontSize = 20, Foreground = Ink, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
            col.Children.Add(g);

            var pct = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 5, 0, 0) };
            if (d.Charging) pct.Children.Add(new TextBlock { Text = "", FontFamily = Icons, FontSize = 11, Foreground = color, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 2, 0) });
            pct.Children.Add(Text(d.Percent >= 0 ? d.Percent + " %" : "—", 13, Ink, FontWeights.SemiBold));
            col.Children.Add(pct);
            var name = Text(d.Short, 11, Sub, FontWeights.Normal);
            name.HorizontalAlignment = HorizontalAlignment.Center;
            name.MaxWidth = 62;
            col.Children.Add(name);
            return col;
        }
    }

    /// <summary>Lecture des niveaux de batterie (propriétés Bluetooth de Windows + manettes PlayStation en HID).</summary>
    static class Batteries
    {
        public class Device
        {
            public string Name, Glyph;
            public int Percent = -1;
            public bool Charging;
            public string Clean { get { return System.Text.RegularExpressions.Regex.Replace(Name ?? "", @"\s*\((BT|LE)\)\s*", " ").Trim(); } }
            public string Short
            {
                get
                {
                    string n = Clean;
                    var w = n.Split(' ');
                    return w.Length > 1 && w[0].Length <= 10 ? w[0] + " " + w[1] : n;
                }
            }
        }

        [StructLayout(LayoutKind.Sequential)] struct DEVPROPKEY { public Guid fmtid; public uint pid; public DEVPROPKEY(string g, uint p) { fmtid = new Guid(g); pid = p; } }
        [StructLayout(LayoutKind.Sequential)] struct SP_DEVINFO_DATA { public uint cbSize; public Guid ClassGuid; public uint DevInst; public IntPtr Reserved; }
        [StructLayout(LayoutKind.Sequential)] struct SP_DEVICE_INTERFACE_DATA { public uint cbSize; public Guid InterfaceClassGuid; public uint Flags; public IntPtr Reserved; }
        [StructLayout(LayoutKind.Sequential)]
        struct HIDP_CAPS
        {
            public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
            public ushort a, b, c, d, e, f, g, h, i, j;
        }
        [StructLayout(LayoutKind.Sequential)] struct SYSTEM_POWER_STATUS { public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag; public int BatteryLifeTime, BatteryFullLifeTime; }
        [StructLayout(LayoutKind.Sequential)] struct HIDD_ATTRIBUTES { public int Size; public ushort VendorID, ProductID, VersionNumber; }

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] static extern IntPtr SetupDiGetClassDevs(IntPtr classGuid, string enumerator, IntPtr hwnd, uint flags);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, string enumerator, IntPtr hwnd, uint flags);
        [DllImport("setupapi.dll")] static extern bool SetupDiEnumDeviceInfo(IntPtr set, uint index, ref SP_DEVINFO_DATA data);
        [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] static extern bool SetupDiGetDeviceInstanceId(IntPtr set, ref SP_DEVINFO_DATA data, StringBuilder id, int size, out int req);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] static extern bool SetupDiGetDeviceProperty(IntPtr set, ref SP_DEVINFO_DATA data, ref DEVPROPKEY key, out uint type, byte[] buf, int size, out int req, uint flags);
        [DllImport("setupapi.dll")] static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr devInfo, ref Guid guid, uint index, ref SP_DEVICE_INTERFACE_DATA data);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref SP_DEVICE_INTERFACE_DATA data, IntPtr detail, int size, out int req, IntPtr devInfo);
        [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid g);
        [DllImport("hid.dll")] static extern bool HidD_GetAttributes(SafeFileHandle h, ref HIDD_ATTRIBUTES a);
        [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr data);
        [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr data);
        [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr data, ref HIDP_CAPS caps);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sa, uint disp, uint flags, IntPtr tmpl);
        [DllImport("kernel32.dll")] static extern bool CancelIoEx(SafeFileHandle h, IntPtr ov);
        [DllImport("kernel32.dll")] static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS s);

        static readonly DEVPROPKEY KeyBattery = new DEVPROPKEY("104EA319-6EE2-4701-BD47-8DDBF425BBE5", 2);
        static readonly DEVPROPKEY KeyConnected = new DEVPROPKEY("83DA6326-97A6-4088-9453-A1923F573B29", 15);
        static readonly DEVPROPKEY KeyContainer = new DEVPROPKEY("8C7ED206-3F8A-4827-B3AB-AE9E1FAEFC6C", 2);
        static readonly DEVPROPKEY KeyFriendly = new DEVPROPKEY("A45C254E-DF1C-4EFD-8020-67D146A850E0", 14);
        static readonly DEVPROPKEY KeyDesc = new DEVPROPKEY("A45C254E-DF1C-4EFD-8020-67D146A850E0", 2);
        static readonly DEVPROPKEY KeyClassOfDevice = new DEVPROPKEY("2BD67D8B-8BEB-48D5-87E0-6CDA3428040A", 10);

        class Node { public string Id, Name; public Guid Container; public int Battery = -1; public bool? Connected; public uint Cod; }

        /// <summary>Casques, écouteurs et enceintes Bluetooth connectés (lecture légère : ni manettes ni souris).</summary>
        public static List<Device> Headsets() { return Bluetooth().Where(d => d.Glyph == "\uE7F6").ToList(); }

        static List<Device> Bluetooth()
        {
            var nodes = new List<Node>();
            foreach (var en in new[] { "BTHENUM", "BTHLE", "BTHLEDevice" }) nodes.AddRange(Nodes(en));

            var result = new List<Device>();
            foreach (var dev in nodes.Where(n => n.Connected == true && (n.Id.StartsWith(@"BTHENUM\DEV_", StringComparison.OrdinalIgnoreCase) || n.Id.StartsWith(@"BTHLE\DEV_", StringComparison.OrdinalIgnoreCase))))
            {
                if (result.Any(r => r.Name == dev.Name)) continue;
                var same = nodes.Where(n => n.Container == dev.Container && dev.Container != Guid.Empty).ToList();
                if (same.Count == 0) same.Add(dev);
                int bat = same.Select(n => n.Battery).DefaultIfEmpty(-1).Max();
                bool audio = same.Any(n => (n.Name ?? "").IndexOf("Hands-Free", StringComparison.OrdinalIgnoreCase) >= 0 || (n.Name ?? "").IndexOf("Avrcp", StringComparison.OrdinalIgnoreCase) >= 0);
                result.Add(new Device { Name = dev.Name, Percent = bat, Glyph = GlyphFor(dev.Name, dev.Cod, audio) });
            }
            return result;
        }

        public static List<Device> Read()
        {
            var result = Bluetooth();

            // Manettes PlayStation : Windows ne donne pas leur batterie, on la lit dans ce qu'elles envoient.
            foreach (var pad in PlayStationPads())
            {
                var match = result.FirstOrDefault(r => r.Glyph == GlyphPad && r.Percent < 0);
                if (match != null) { match.Percent = pad.Percent; match.Charging = pad.Charging; }
                else if (!result.Any(r => r.Name == pad.Name)) result.Add(pad);
            }

            // Souris WLMOUSE (récepteur 2,4 GHz ou câble) : protocole du fabricant.
            foreach (var m in WlMice())
                if (!result.Any(r => r.Name == m.Name)) result.Add(m);

            // Ordinateur portable : sa propre batterie.
            SYSTEM_POWER_STATUS ps;
            if (GetSystemPowerStatus(out ps) && (ps.BatteryFlag & 128) == 0 && ps.BatteryLifePercent <= 100)
                result.Insert(0, new Device { Name = "Ce PC", Percent = ps.BatteryLifePercent, Charging = ps.ACLineStatus == 1 && ps.BatteryLifePercent < 100, Glyph = "" });

            // Les appareils dont on connaît la batterie d'abord.
            return result.OrderBy(d => d.Percent < 0 ? 1 : 0).ToList();
        }

        const string GlyphPad = "";

        static string GlyphFor(string name, uint cod, bool audio)
        {
            string n = (name ?? "").ToLowerInvariant();
            uint major = (cod >> 8) & 0x1F, minor = (cod >> 2) & 0x3F;
            if (n.Contains("controller") || n.Contains("manette") || n.Contains("gamepad") || n.Contains("dualsense") || n.Contains("xbox") || n.Contains("joy-con") || (major == 5 && ((minor & 0x0F) == 1 || (minor & 0x0F) == 2))) return GlyphPad;
            if (n.Contains("mouse") || n.Contains("souris") || (major == 5 && (minor & 0x20) != 0)) return "";
            if (n.Contains("keyboard") || n.Contains("clavier") || (major == 5 && (minor & 0x10) != 0)) return "";
            if (audio || major == 4 || n.Contains("buds") || n.Contains("airpods") || n.Contains("headset") || n.Contains("casque")) return "";
            if (n.Contains("watch") || n.Contains("montre")) return "";
            if (major == 2) return "";
            return "";
        }

        static List<Node> Nodes(string enumerator)
        {
            var list = new List<Node>();
            IntPtr set = SetupDiGetClassDevs(IntPtr.Zero, enumerator, IntPtr.Zero, 0x2 /*PRESENT*/ | 0x4 /*ALLCLASSES*/);
            if (set == IntPtr.Zero || set == new IntPtr(-1)) return list;
            try
            {
                var data = new SP_DEVINFO_DATA { cbSize = (uint)Marshal.SizeOf(typeof(SP_DEVINFO_DATA)) };
                for (uint i = 0; SetupDiEnumDeviceInfo(set, i, ref data); i++)
                {
                    var sb = new StringBuilder(512); int req;
                    if (!SetupDiGetDeviceInstanceId(set, ref data, sb, sb.Capacity, out req)) continue;
                    var n = new Node { Id = sb.ToString() };
                    byte[] v;
                    if ((v = Prop(set, ref data, KeyFriendly)) != null || (v = Prop(set, ref data, KeyDesc)) != null) n.Name = Encoding.Unicode.GetString(v).TrimEnd('\0');
                    if ((v = Prop(set, ref data, KeyContainer)) != null && v.Length == 16) n.Container = new Guid(v);
                    if ((v = Prop(set, ref data, KeyBattery)) != null && v.Length >= 1 && v[0] <= 100) n.Battery = v[0];
                    if ((v = Prop(set, ref data, KeyConnected)) != null && v.Length >= 1) n.Connected = v[0] != 0;
                    if ((v = Prop(set, ref data, KeyClassOfDevice)) != null && v.Length >= 4) n.Cod = BitConverter.ToUInt32(v, 0);
                    list.Add(n);
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
            return list;
        }

        static byte[] Prop(IntPtr set, ref SP_DEVINFO_DATA data, DEVPROPKEY key)
        {
            uint type; int req;
            var buf = new byte[512];
            if (!SetupDiGetDeviceProperty(set, ref data, ref key, out type, buf, buf.Length, out req, 0)) return null;
            var r = new byte[req];
            Array.Copy(buf, r, Math.Min(req, buf.Length));
            return r;
        }

        // ---- Souris WLMOUSE (Beast Max, Beast X, Sword X…)

        [DllImport("hid.dll")] static extern bool HidD_GetFeature(SafeFileHandle h, byte[] b, int len);
        [DllImport("hid.dll")] static extern bool HidD_SetFeature(SafeFileHandle h, byte[] b, int len);
        [DllImport("hid.dll", CharSet = CharSet.Unicode)] static extern bool HidD_GetProductString(SafeFileHandle h, StringBuilder b, int len);

        /// <summary>Dernier niveau connu de chaque souris : une souris en veille ne répond pas, on garde sa valeur.</summary>
        static readonly Dictionary<string, Device> lastMouse = new Dictionary<string, Device>();

        /// <summary>Demande d'état (commande 0x83) sur la collection fabricant FFFF:0000 (interface 2, rapport « feature » de 65 octets).
        /// Réponse : 00 A1 00 02 02 00 83 [en charge] [pourcentage]. A0 = la souris ne répond pas (veille), A4 = aucune souris sur ce récepteur.</summary>
        static IEnumerable<Device> WlMice()
        {
            var found = new List<Device>();
            Guid hid; HidD_GetHidGuid(out hid);
            IntPtr set = SetupDiGetClassDevs(ref hid, null, IntPtr.Zero, 0x2 | 0x10);
            if (set == IntPtr.Zero || set == new IntPtr(-1)) return found;
            try
            {
                var iface = new SP_DEVICE_INTERFACE_DATA { cbSize = (uint)Marshal.SizeOf(typeof(SP_DEVICE_INTERFACE_DATA)) };
                for (uint i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hid, i, ref iface); i++)
                {
                    string path = InterfacePath(set, ref iface);
                    if (path == null || path.IndexOf("vid_36a7", StringComparison.OrdinalIgnoreCase) < 0 || path.IndexOf("mi_02", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    try
                    {
                        var d = QueryWl(path);
                        if (d != null && !found.Any(f => f.Name == d.Name)) found.Add(d);
                    }
                    catch { }
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
            return found;
        }

        static Device QueryWl(string path)
        {
            using (var h = CreateFile(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
            {
                if (h.IsInvalid) return null;
                IntPtr pp; var caps = new HIDP_CAPS();
                if (!HidD_GetPreparsedData(h, out pp)) return null;
                try { HidP_GetCaps(pp, ref caps); } finally { HidD_FreePreparsedData(pp); }
                if (caps.UsagePage != 0xFFFF || caps.FeatureReportByteLength != 65) return null;

                var sb = new StringBuilder(128);
                HidD_GetProductString(h, sb, 256);
                string name = System.Text.RegularExpressions.Regex.Replace(sb.ToString(), @"\s*(\d+K\s*)?RECEIVER\s*$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();
                if (name.Length == 0) name = "Souris WLMOUSE";
                name = System.Globalization.CultureInfo.CurrentCulture.TextInfo.ToTitleCase(name.ToLowerInvariant()).Replace("Wlmouse", "WLMOUSE");
                string key = path.ToLowerInvariant();

                var q = new byte[65];
                q[3] = 2; q[4] = 2; q[6] = 0x83;
                if (!HidD_SetFeature(h, q, 65)) return null;
                byte status = 0;
                var r = new byte[65];
                for (int t = 0; t < 8; t++)
                {
                    System.Threading.Thread.Sleep(60);
                    if (!HidD_GetFeature(h, r, 65)) return null;
                    status = r[1];
                    if (status == 0xA1 && r[6] == 0x83) break;
                }
                if (status == 0xA4) return null; // aucune souris appairée sur ce récepteur
                if (status == 0xA1 && r[6] == 0x83 && r[8] <= 100)
                {
                    var d = new Device { Name = name, Glyph = "", Percent = r[8], Charging = r[7] == 1 && r[8] < 100 };
                    lastMouse[key] = d;
                    return d;
                }
                // En veille : dernier niveau connu, sinon « — ».
                Device last;
                if (lastMouse.TryGetValue(key, out last)) return last;
                return new Device { Name = name, Glyph = "" };
            }
        }

        // ---- Manettes PlayStation (DualSense, DualSense Edge, DualShock 4)

        static IEnumerable<Device> PlayStationPads()
        {
            var found = new List<Device>();
            Guid hid; HidD_GetHidGuid(out hid);
            IntPtr set = SetupDiGetClassDevs(ref hid, null, IntPtr.Zero, 0x2 | 0x10 /*DEVICEINTERFACE*/);
            if (set == IntPtr.Zero || set == new IntPtr(-1)) return found;
            try
            {
                var iface = new SP_DEVICE_INTERFACE_DATA { cbSize = (uint)Marshal.SizeOf(typeof(SP_DEVICE_INTERFACE_DATA)) };
                for (uint i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hid, i, ref iface); i++)
                {
                    string path = InterfacePath(set, ref iface);
                    if (path == null || path.IndexOf("054c", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    var d = ReadPad(path);
                    if (d != null && !found.Any(f => f.Name == d.Name)) found.Add(d);
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
            return found;
        }

        static string InterfacePath(IntPtr set, ref SP_DEVICE_INTERFACE_DATA iface)
        {
            int req;
            SetupDiGetDeviceInterfaceDetail(set, ref iface, IntPtr.Zero, 0, out req, IntPtr.Zero);
            if (req <= 0) return null;
            IntPtr buf = Marshal.AllocHGlobal(req);
            try
            {
                Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
                if (!SetupDiGetDeviceInterfaceDetail(set, ref iface, buf, req, out req, IntPtr.Zero)) return null;
                return Marshal.PtrToStringUni(buf + 4);
            }
            finally { Marshal.FreeHGlobal(buf); }
        }

        static Device ReadPad(string path)
        {
            using (var h = CreateFile(path, 0x80000000 /*GENERIC_READ*/, 3, IntPtr.Zero, 3 /*OPEN_EXISTING*/, 0x40000000 /*OVERLAPPED*/, IntPtr.Zero))
            {
                if (h.IsInvalid) return null;
                var attr = new HIDD_ATTRIBUTES { Size = Marshal.SizeOf(typeof(HIDD_ATTRIBUTES)) };
                if (!HidD_GetAttributes(h, ref attr) || attr.VendorID != 0x054C) return null;
                bool dualsense = attr.ProductID == 0x0CE6 || attr.ProductID == 0x0DF2;
                bool ds4 = attr.ProductID == 0x05C4 || attr.ProductID == 0x09CC;
                if (!dualsense && !ds4) return null;

                IntPtr pp; var caps = new HIDP_CAPS();
                if (!HidD_GetPreparsedData(h, out pp)) return null;
                try { HidP_GetCaps(pp, ref caps); } finally { HidD_FreePreparsedData(pp); }
                if (caps.InputReportByteLength < 10) return null;

                using (var fs = new FileStream(h, FileAccess.Read, 1, true))
                {
                    var buf = new byte[caps.InputReportByteLength];
                    for (int tries = 0; tries < 4; tries++)
                    {
                        int n;
                        try
                        {
                            var ar = fs.BeginRead(buf, 0, buf.Length, null, null);
                            if (!ar.AsyncWaitHandle.WaitOne(500)) { CancelIoEx(h, IntPtr.Zero); try { fs.EndRead(ar); } catch { } return null; }
                            n = fs.EndRead(ar);
                        }
                        catch { return null; }

                        int b = -1; bool ps4 = !dualsense;
                        if (dualsense)
                        {
                            if (buf[0] == 0x31 && n >= 56) b = buf[54];      // Bluetooth, rapport complet
                            else if (buf[0] == 0x01 && n >= 64) b = buf[53]; // câble USB
                        }
                        else
                        {
                            if (buf[0] == 0x11 && n >= 34) b = buf[32];
                            else if (buf[0] == 0x01 && n >= 64) b = buf[30];
                        }
                        if (b < 0) continue;

                        var d = new Device { Name = dualsense ? "DualSense" : "DualShock 4", Glyph = GlyphPad };
                        if (ps4)
                        {
                            bool cable = (b & 0x10) != 0; int lvl = b & 0x0F;
                            d.Percent = Math.Min(100, cable ? lvl * 10 : lvl * 10 + 5);
                            d.Charging = cable && lvl < 11;
                        }
                        else
                        {
                            int lvl = b & 0x0F, st = b >> 4;
                            d.Percent = st == 2 ? 100 : Math.Min(100, lvl * 10 + 5);
                            d.Charging = st == 1;
                        }
                        return d;
                    }
                    // Mode simplifié (aucun jeu ne l'a encore réveillée) : connectée, niveau inconnu.
                    return new Device { Name = dualsense ? "DualSense" : "DualShock 4", Glyph = GlyphPad };
                }
            }
        }
    }

    // ===================================================================== Réseau

    /// <summary>Débit descendant / montant en direct (avec courbe sur une minute) et ping.</summary>
    class NetworkWidget : Widget
    {
        public override string Id { get { return "network"; } }
        public override double H { get { return 150; } }
        TextBlock icon, name, ping, down, up, downUnit, upUnit;
        Polyline downLine, upLine;
        Polygon downArea;
        const int Points = 60;
        const double GW = W - 40, GH = 34;
        readonly List<double> downHist = new List<double>(), upHist = new List<double>();
        long lastRx = -1, lastTx = -1;
        readonly Stopwatch clock = Stopwatch.StartNew();
        double lastT;
        DateTime nextName = DateTime.MinValue, nextPing = DateTime.MinValue;
        bool pinging;

        protected override FrameworkElement Build()
        {
            var sp = new StackPanel();
            var top = new Grid();
            var left = new StackPanel { Orientation = Orientation.Horizontal };
            icon = new TextBlock { Text = "", FontFamily = Icons, FontSize = 14, Foreground = Sub, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 8, 0) };
            name = Text("Réseau", 14, Sub, FontWeights.SemiBold);
            name.MaxWidth = 160;
            left.Children.Add(icon); left.Children.Add(name);
            top.Children.Add(left);
            ping = Text("", 13, Sub, FontWeights.Normal);
            ping.HorizontalAlignment = HorizontalAlignment.Right;
            top.Children.Add(ping);
            sp.Children.Add(top);

            var speeds = new Grid { Margin = new Thickness(0, 4, 0, 4) };
            speeds.ColumnDefinitions.Add(new ColumnDefinition());
            speeds.ColumnDefinitions.Add(new ColumnDefinition());
            var dl = Speed("", Accent, out down, out downUnit);
            var ul = Speed("", Sub, out up, out upUnit);
            Grid.SetColumn(ul, 1);
            speeds.Children.Add(dl); speeds.Children.Add(ul);
            sp.Children.Add(speeds);

            var graph = new Canvas { Width = GW, Height = GH, ClipToBounds = true };
            var acc = ((SolidColorBrush)Accent).Color;
            downArea = new Polygon { Fill = new SolidColorBrush(Color.FromArgb(60, acc.R, acc.G, acc.B)) };
            downLine = new Polyline { Stroke = Accent, StrokeThickness = 1.6, StrokeLineJoin = PenLineJoin.Round };
            upLine = new Polyline { Stroke = Sub, StrokeThickness = 1.2, StrokeLineJoin = PenLineJoin.Round, Opacity = 0.8 };
            graph.Children.Add(downArea); graph.Children.Add(downLine); graph.Children.Add(upLine);
            sp.Children.Add(graph);
            return sp;
        }

        StackPanel Speed(string glyph, Brush color, out TextBlock value, out TextBlock unit)
        {
            var p = new StackPanel { Orientation = Orientation.Horizontal };
            p.Children.Add(new TextBlock { Text = glyph, FontFamily = Icons, FontSize = 14, Foreground = color, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 4, 6, 0), FontWeight = FontWeights.Bold });
            value = new TextBlock { Text = "0", FontFamily = Display, FontSize = 28, FontWeight = FontWeights.Light, Foreground = Ink, VerticalAlignment = VerticalAlignment.Bottom };
            unit = new TextBlock { Text = "kb/s", FontSize = 12, Foreground = Sub, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(5, 0, 0, 6) };
            p.Children.Add(value); p.Children.Add(unit);
            return p;
        }

        public override void Tick()
        {
            long rx = 0, tx = 0;
            NetworkInterface main = null; long mainBytes = -1;
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback || ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                    string d = (ni.Description ?? "") + " " + ni.Name;
                    if (System.Text.RegularExpressions.Regex.IsMatch(d, "Hyper-V|vEthernet|VirtualBox|VMware|WAN Miniport|Loopback|Bluetooth|Npcap|WSL|Docker", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) continue;
                    var st = ni.GetIPStatistics();
                    rx += st.BytesReceived; tx += st.BytesSent;
                    if (st.BytesReceived + st.BytesSent > mainBytes) { mainBytes = st.BytesReceived + st.BytesSent; main = ni; }
                }
            }
            catch { return; }

            double t = clock.Elapsed.TotalSeconds;
            if (lastRx >= 0 && t > lastT)
            {
                double dt = t - lastT;
                double dBits = Math.Max(0, rx - lastRx) * 8 / dt, uBits = Math.Max(0, tx - lastTx) * 8 / dt;
                Push(downHist, dBits); Push(upHist, uBits);
                Format(dBits, down, downUnit);
                Format(uBits, up, upUnit);
                Draw();
            }
            lastRx = rx; lastTx = tx; lastT = t;

            if (DateTime.Now >= nextName)
            {
                nextName = DateTime.Now.AddSeconds(10);
                UpdateName(main);
            }
            if (!pinging && DateTime.Now >= nextPing)
            {
                nextPing = DateTime.Now.AddSeconds(2);
                Ping();
            }
        }

        static void Push(List<double> h, double v) { h.Add(v); if (h.Count > Points) h.RemoveAt(0); }

        static void Format(double bits, TextBlock value, TextBlock unit)
        {
            var c = CultureInfo.CurrentCulture;
            if (bits >= 1e9) { value.Text = (bits / 1e9).ToString(bits >= 1e10 ? "0" : "0.0", c); unit.Text = "Gb/s"; }
            else if (bits >= 1e6) { value.Text = (bits / 1e6).ToString(bits >= 1e7 ? "0" : "0.0", c); unit.Text = "Mb/s"; }
            else { value.Text = Math.Round(bits / 1e3).ToString(c); unit.Text = "kb/s"; }
        }

        void Draw()
        {
            double max = Math.Max(1e5, Math.Max(downHist.Concat(upHist).DefaultIfEmpty(0).Max(), 1));
            downLine.Points = Line(downHist, max);
            upLine.Points = Line(upHist, max);
            var area = new PointCollection(downLine.Points);
            if (area.Count > 0) { area.Add(new Point(area[area.Count - 1].X, GH)); area.Add(new Point(area[0].X, GH)); }
            downArea.Points = area;
        }

        static PointCollection Line(List<double> h, double max)
        {
            var pts = new PointCollection();
            double step = GW / (Points - 1);
            double x0 = GW - (h.Count - 1) * step;
            for (int i = 0; i < h.Count; i++)
                pts.Add(new Point(x0 + i * step, GH - 1.5 - (GH - 3) * Math.Min(1, h[i] / max)));
            return pts;
        }

        void UpdateName(NetworkInterface main)
        {
            if (main == null) { name.Text = "Hors ligne"; icon.Text = ""; return; }
            bool wifi = main.NetworkInterfaceType == NetworkInterfaceType.Wireless80211;
            icon.Text = wifi ? "" : "";
            string label = wifi ? "Wi-Fi" : "Ethernet";
#if WINRT
            try
            {
                var prof = Windows.Networking.Connectivity.NetworkInformation.GetInternetConnectionProfile();
                if (prof != null && !string.IsNullOrEmpty(prof.ProfileName))
                {
                    label = prof.ProfileName;
                    if (prof.IsWlanConnectionProfile) icon.Text = "";
                }
                else if (prof == null) label = "Pas d'Internet";
            }
            catch { }
#endif
            name.Text = label;
        }

        async void Ping()
        {
            pinging = true;
            try
            {
                using (var p = new System.Net.NetworkInformation.Ping())
                {
                    var r = await p.SendPingAsync("1.1.1.1", 1500);
                    if (r.Status == IPStatus.Success)
                    {
                        long ms = r.RoundtripTime;
                        ping.Text = "Ping " + ms + " ms";
                        ping.Foreground = ms <= 40 ? (Brush)new SolidColorBrush(Color.FromRgb(52, 199, 89))
                            : ms <= 100 ? new SolidColorBrush(Color.FromRgb(255, 159, 10)) : new SolidColorBrush(Color.FromRgb(255, 69, 58));
                    }
                    else { ping.Text = "Ping —"; ping.Foreground = Sub; }
                }
            }
            catch { ping.Text = "Ping —"; ping.Foreground = Sub; }
            finally { pinging = false; }
        }
    }
}
