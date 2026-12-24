using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Galet
{
    /// <summary>
    /// Données vivantes données aux fonds web (météo, processeur, carte graphique, mémoire, morceau en cours).
    /// La page reste privée d'Internet : c'est Galet qui va chercher la météo, pour la ville choisie dans ses
    /// réglages, et qui répond à la place des services de localisation (l'adresse IP n'est envoyée à personne d'autre).
    /// </summary>
    static class WebLive
    {
        /// <summary>Ville des réglages de Galet ("" : la météo garde la ville choisie par l'auteur du fond).</summary>
        public static Func<string> City = delegate { return ""; };

        static string placeCity, placeName, placeLat, placeLon;

        // ================================================================== Météo

        /// <summary>Vrai pour les seules adresses auxquelles Galet répond lui-même.</summary>
        public static bool Handles(string uri)
        {
            Uri u;
            if (!Uri.TryCreate(uri, UriKind.Absolute, out u) || u.Scheme != "https") return false;
            return u.Host == "api.open-meteo.com" && u.AbsolutePath == "/v1/forecast" ||
                   u.Host == "ipapi.co" && u.AbsolutePath == "/json/" ||
                   u.Host == "get.geojs.io" && u.AbsolutePath == "/v1/ip/geo.json";
        }

        /// <summary>Réponse (texte JSON), ou null si elle est indisponible.</summary>
        public static async Task<string> Answer(string uri)
        {
            var u = new Uri(uri);
            bool place = await FindPlace();
            if (u.Host != "api.open-meteo.com")
            {
                if (!place) return null;
                return new JavaScriptSerializer().Serialize(new Dictionary<string, object> { { "latitude", placeLat }, { "longitude", placeLon }, { "city", placeName } });
            }
            string q = u.Query;
            if (q.Length > 1200 || !Regex.IsMatch(q, @"^\?[A-Za-z0-9_=&,.\-%]*$")) return null;
            if (place)
            {
                q = Regex.Replace(q, @"(?<=[?&]latitude=)[^&]*", placeLat);
                q = Regex.Replace(q, @"(?<=[?&]longitude=)[^&]*", placeLon);
            }
            return await Download("https://api.open-meteo.com/v1/forecast" + q);
        }

        static async Task<bool> FindPlace()
        {
            string c = (City() ?? "").Trim();
            if (c.Length == 0) return false;
            if (c == placeCity) return true;
            string geo = await Download("https://geocoding-api.open-meteo.com/v1/search?count=1&language=fr&name=" + Uri.EscapeDataString(c));
            if (geo == null) return false;
            try
            {
                var g = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(geo);
                object found;
                var list = g.TryGetValue("results", out found) ? found as System.Collections.ArrayList : null;
                if (list == null || list.Count == 0) return false;
                var p = (Dictionary<string, object>)list[0];
                placeLat = Convert.ToDouble(p["latitude"]).ToString(CultureInfo.InvariantCulture);
                placeLon = Convert.ToDouble(p["longitude"]).ToString(CultureInfo.InvariantCulture);
                placeName = Convert.ToString(p["name"]);
                placeCity = c;
                return true;
            }
            catch { return false; }
        }

        static async Task<string> Download(string address)
        {
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                using (var web = new WebClient { Encoding = Encoding.UTF8 })
                {
                    web.Headers[HttpRequestHeader.UserAgent] = "Galet";
                    return await web.DownloadStringTaskAsync(address);
                }
            }
            catch (Exception ex) { Log.Write("Météo du fond web : " + ex.Message); return null; }
        }

        /// <summary>
        /// Exécuté avant la page : les fonds faits avec l'éditeur de DesktopHut passent par DHRuntime.boot(scène) ;
        /// la ville de l'auteur y est retirée, la page demande alors la position, et Galet répond avec la ville des réglages.
        /// </summary>
        public static string StartScript()
        {
            if ((City() ?? "").Trim().Length == 0) return "";
            return "(function(){try{['dh:ipgeo2','dh:geo2','dhwx:ip','dhwx:geo'].forEach(function(k){localStorage.removeItem(k);});}catch(e){}" +
                   "var r;try{Object.defineProperty(window,'DHRuntime',{configurable:true,get:function(){return r;},set:function(v){r=v;" +
                   "try{var b=v.boot;v.boot=function(s){try{(s.layers||[]).forEach(function(l){var p=l.p;if(p&&'city' in p&&'lat' in p){p.city='';p.lat='';p.lon='';p.useGeo=false;}});}catch(e){}" +
                   "return b.apply(this,arguments);};}catch(e){}}});}catch(e){}})();";
        }

        // ================================================================== Processeur, carte graphique, mémoire

        [StructLayout(LayoutKind.Sequential)]
        struct MEMORYSTATUSEX { public uint dwLength, dwMemoryLoad; public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual; }
        [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);

        static PerformanceCounter cpu;
        static Dictionary<string, CounterSample> gpuBefore = new Dictionary<string, CounterSample>();

        /// <summary>Mesures au format compris par ces pages. Lent (quelques dizaines de ms) : à appeler hors du fil de l'interface.</summary>
        public static string Measure()
        {
            double c = 0;
            try
            {
                if (cpu == null) { cpu = new PerformanceCounter("Processor Information", "% Processor Time", "_Total"); cpu.NextValue(); }
                else c = Math.Min(100, cpu.NextValue());
            }
            catch { }
            var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX)) };
            GlobalMemoryStatusEx(ref m);
            double total = m.ullTotalPhys / 1048576.0, free = m.ullAvailPhys / 1048576.0;
            return new JavaScriptSerializer().Serialize(new Dictionary<string, object> {
                { "CurrentCpu", Math.Round(c, 1) }, { "CurrentGpu3D", Math.Round(Gpu(), 1) },
                { "CurrentRamAvail", Math.Round(free) }, { "TotalRam", Math.Round(total) } });
        }

        /// <summary>Occupation 3D, comme dans le Gestionnaire des tâches : somme des programmes sur chaque moteur, le plus chargé compte.</summary>
        static double Gpu()
        {
            try
            {
                var data = new PerformanceCounterCategory("GPU Engine").ReadCategory()["Utilization Percentage"];
                var now = new Dictionary<string, CounterSample>();
                var sums = new Dictionary<string, double>();
                foreach (InstanceData d in data.Values)
                {
                    if (!d.InstanceName.EndsWith("engtype_3D", StringComparison.OrdinalIgnoreCase)) continue;
                    now[d.InstanceName] = d.Sample;
                    CounterSample before;
                    if (!gpuBefore.TryGetValue(d.InstanceName, out before)) continue;
                    int i = d.InstanceName.IndexOf("luid", StringComparison.OrdinalIgnoreCase);
                    string engine = i < 0 ? "" : d.InstanceName.Substring(i);
                    double s;
                    sums.TryGetValue(engine, out s);
                    sums[engine] = s + CounterSample.Calculate(before, d.Sample);
                }
                gpuBefore = now;
                double best = 0;
                foreach (var v in sums.Values) best = Math.Max(best, v);
                return Math.Min(100, best);
            }
            catch { return 0; }
        }

        /// <summary>Transmet les mesures et le morceau en cours à la page, si elle sait les afficher.</summary>
        public static string Push(string measures, string title, string artist)
        {
            var json = new JavaScriptSerializer();
            string track = string.IsNullOrEmpty(title) ? "null" : json.Serialize(new Dictionary<string, object> { { "Title", title }, { "Artist", artist ?? "" } });
            return "(function(){try{if(window.livelySystemInformation)livelySystemInformation(" + measures + ");" +
                   "if(window.livelyCurrentTrack)livelyCurrentTrack(" + track + ");}catch(e){}})();";
        }
    }
}
