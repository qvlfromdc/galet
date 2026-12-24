using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace Galet
{
    /// <summary>
    /// Les textes d'une scène (heure, jour, date…) sont calculés par de petits scripts JavaScript fournis par
    /// l'auteur du fond. Ils sont exécutés par le moteur JavaScript de Windows (chakra.dll), dans un bac à sable :
    /// aucun accès aux fichiers, au réseau ni au reste de Galet, pas de compilation en code machine,
    /// mémoire plafonnée, et un script trop long est coupé puis remplacé par son texte fixe.
    /// </summary>
    sealed class SceneScripts : IDisposable
    {
        const string Dll = "chakra.dll";
        [DllImport(Dll)] static extern int JsCreateRuntime(int attributes, IntPtr threadService, out IntPtr runtime);
        [DllImport(Dll)] static extern int JsCreateContext(IntPtr runtime, out IntPtr context);
        [DllImport(Dll)] static extern int JsSetCurrentContext(IntPtr context);
        [DllImport(Dll, CharSet = CharSet.Unicode)] static extern int JsRunScript(string script, UIntPtr sourceContext, string sourceUrl, out IntPtr result);
        [DllImport(Dll)] static extern int JsConvertValueToString(IntPtr value, out IntPtr text);
        [DllImport(Dll)] static extern int JsStringToPointer(IntPtr value, out IntPtr chars, out UIntPtr length);
        [DllImport(Dll)] static extern int JsSetRuntimeMemoryLimit(IntPtr runtime, UIntPtr limit);
        [DllImport(Dll)] static extern int JsDisableRuntimeExecution(IntPtr runtime);
        [DllImport(Dll)] static extern int JsGetAndClearException(out IntPtr exception);
        [DllImport(Dll)] static extern int JsDisposeRuntime(IntPtr runtime);

        // Pas de tâches de fond, interruption possible, pas de code machine généré, pas d'eval.
        const int Attributes = 0x1 | 0x2 | 0x8 | 0x10;
        const int MaxMilliseconds = 400;

        IntPtr runtime, context;
        bool dead;
        int count;
        Timer guard;
        readonly List<string> fallback = new List<string>(); // texte de secours de chaque script
        readonly List<bool> broken = new List<bool>();

        // Ce que les scripts voient du « moteur » : uniquement de quoi lire l'heure et leurs réglages.
        const string Prelude = @"
var __s = [];
var __shared = {};
var __engine = { frametime: 1, runtime: 0, timeOfDay: 0, userProperties: {},
  isDesktopDevice: function(){ return true; }, isMobileDevice: function(){ return false; },
  isWallpaper: function(){ return true; }, isScreensaver: function(){ return false; }, isRunningInEditor: function(){ return false; } };
var __console = { log: function(){}, error: function(){} };
function __mk(p) {
  var o = {}, b = {};
  function add(d) {
    if (d && d.name !== undefined) {
      var v = d.value;
      if (v === undefined && d.options && d.options.length) v = d.options[0].value;
      o[d.name] = v;
    }
    return px;
  }
  b.finish = function() { for (var k in p) o[k] = p[k]; return o; };
  var px = new Proxy(b, { get: function(t, k) { return k in t ? t[k] : add; } });
  return px;
}
function __tick() {
  var d = new Date();
  __engine.timeOfDay = (d.getHours() * 3600 + d.getMinutes() * 60 + d.getSeconds()) / 86400;
  __engine.runtime += 1;
}
function __u(i) {
  var s = __s[i];
  if (s.update) { var r = s.update(s.value); if (r !== undefined && r !== null) s.value = r; }
  return String(s.value);
}
";

        public SceneScripts(Dictionary<string, object> userProperties)
        {
            try
            {
                if (JsCreateRuntime(Attributes, IntPtr.Zero, out runtime) != 0) { dead = true; return; }
                JsSetRuntimeMemoryLimit(runtime, new UIntPtr(48u * 1024 * 1024));
                if (JsCreateContext(runtime, out context) != 0 || JsSetCurrentContext(context) != 0) { dead = true; return; }
                string ignored;
                if (!Run(Prelude, out ignored)) { dead = true; return; }
                Run("__engine.userProperties = " + new JavaScriptSerializer().Serialize(userProperties ?? new Dictionary<string, object>()) + ";", out ignored);
            }
            catch (Exception ex)
            {
                // chakra.dll absent : les textes restent calculés par la solution de secours.
                Log.Write("Scripts de scène indisponibles : " + ex.Message);
                dead = true;
            }
        }

        /// <summary>Enregistre un script de texte et renvoie son numéro.</summary>
        public int Add(string source, Dictionary<string, object> properties, string value)
        {
            int id = count++;
            fallback.Add(Guess(source, properties, value));
            broken.Add(dead);
            if (dead) return id;

            // Modules ES → script ordinaire : les « export » disparaissent, les « import » ne sont pas gérés.
            string body = Regex.Replace(source ?? "", @"(^|[\r\n;])([ \t]*)export[ \t]+(default[ \t]+)?", "$1$2");
            var json = new JavaScriptSerializer();
            string code =
                "__s[" + id + "] = (function(__p, engine, thisScene, thisLayer, shared, console, input) {\n" +
                "var createScriptProperties = function() { return __mk(__p); };\n" +
                body + "\n" +
                ";return { update: (typeof update === 'function') ? update : null, value: " + json.Serialize(value ?? "") + " };\n" +
                "})(" + json.Serialize(properties ?? new Dictionary<string, object>()) + ", __engine, {}, {}, __shared, __console, {});";
            string ignored;
            if (!Run(code, out ignored)) broken[id] = true;
            return id;
        }

        /// <summary>Texte actuel du script (appelé chaque seconde).</summary>
        public string Update(int id)
        {
            if (id < 0 || id >= count) return "";
            if (!dead && !broken[id])
            {
                string text;
                if (Run("__u(" + id + ")", out text)) return text;
                broken[id] = true;
                Log.Write("Script de scène n°" + id + " arrêté : texte de secours utilisé.");
            }
            return Refresh(fallback[id]);
        }

        public void Tick()
        {
            string ignored;
            if (!dead) Run("__tick()", out ignored);
        }

        bool Run(string code, out string text)
        {
            text = null;
            if (runtime == IntPtr.Zero) return false;
            IntPtr rt = runtime;
            // Garde-fou : un script qui tourne en rond est interrompu, puis tous les scripts de la scène sont abandonnés.
            guard = new Timer(delegate { JsDisableRuntimeExecution(rt); }, null, MaxMilliseconds, Timeout.Infinite);
            int err;
            IntPtr result;
            try { err = JsRunScript(code, UIntPtr.Zero, "scene", out result); }
            finally { guard.Dispose(); guard = null; }
            if (err != 0)
            {
                IntPtr ex;
                if (JsGetAndClearException(out ex) != 0) dead = true; // moteur interrompu ou hors service
                return false;
            }
            IntPtr str, chars;
            UIntPtr len;
            if (JsConvertValueToString(result, out str) != 0 || JsStringToPointer(str, out chars, out len) != 0) return false;
            int n = (int)Math.Min(len.ToUInt64(), 2000);
            text = Marshal.PtrToStringUni(chars, n);
            return true;
        }

        // ------------------------------------------------------------------ Secours sans moteur JavaScript

        /// <summary>Sans moteur : on reconnaît une horloge à ses appels, le reste garde le texte de l'auteur.</summary>
        static string Guess(string source, Dictionary<string, object> p, string value)
        {
            source = source ?? "";
            if (source.Contains("getHours") && source.Contains("getMinutes"))
            {
                bool h24 = !(p != null && p.ContainsKey("use24hFormat") && p["use24hFormat"] is bool && !(bool)p["use24hFormat"]);
                return h24 ? "\u0001HH:mm" : "\u0001hh:mm";
            }
            return value ?? "";
        }

        static string Refresh(string f)
        {
            return f.Length > 0 && f[0] == '\u0001' ? DateTime.Now.ToString(f.Substring(1)) : f;
        }

        public void Dispose()
        {
            if (runtime == IntPtr.Zero) return;
            try { JsSetCurrentContext(IntPtr.Zero); JsDisposeRuntime(runtime); } catch { }
            runtime = IntPtr.Zero;
            dead = true;
        }
    }
}
