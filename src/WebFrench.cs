using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Galet
{
    /// <summary>
    /// Les fonds faits avec l'éditeur de DesktopHut écrivent la date et le temps qu'il fait en anglais.
    /// La copie dépaquetée par Galet est traduite ; le zip d'origine n'est pas touché.
    /// </summary>
    static class WebFrench
    {
        static readonly string[] Lists = {
            "[\"January\",\"February\",\"March\",\"April\",\"May\",\"June\",\"July\",\"August\",\"September\",\"October\",\"November\",\"December\"]",
            "[\"janvier\",\"février\",\"mars\",\"avril\",\"mai\",\"juin\",\"juillet\",\"août\",\"septembre\",\"octobre\",\"novembre\",\"décembre\"]",
            "[\"Sunday\",\"Monday\",\"Tuesday\",\"Wednesday\",\"Thursday\",\"Friday\",\"Saturday\"]",
            "[\"Dimanche\",\"Lundi\",\"Mardi\",\"Mercredi\",\"Jeudi\",\"Vendredi\",\"Samedi\"]" };

        // Code météo, texte anglais, texte français
        static readonly string[] Weather = {
            "0", "Clear sky", "Ciel dégagé", "1", "Mostly clear", "Plutôt dégagé", "2", "Partly cloudy", "Peu nuageux", "3", "Overcast", "Couvert",
            "45", "Fog", "Brouillard", "48", "Rime fog", "Brouillard givrant", "51", "Light drizzle", "Bruine légère", "53", "Drizzle", "Bruine", "55", "Heavy drizzle", "Forte bruine",
            "56", "Freezing drizzle", "Bruine verglaçante", "57", "Freezing drizzle", "Bruine verglaçante", "61", "Light rain", "Pluie légère", "63", "Rain", "Pluie", "65", "Heavy rain", "Forte pluie",
            "66", "Freezing rain", "Pluie verglaçante", "67", "Freezing rain", "Pluie verglaçante", "71", "Light snow", "Neige légère", "73", "Snow", "Neige", "75", "Heavy snow", "Forte neige",
            "77", "Snow grains", "Neige en grains", "80", "Rain showers", "Averses", "81", "Rain showers", "Averses", "82", "Violent showers", "Fortes averses",
            "85", "Snow showers", "Averses de neige", "86", "Heavy snow showers", "Fortes averses de neige", "95", "Thunderstorm", "Orage", "96", "Thunderstorm, hail", "Orage et grêle", "99", "Thunderstorm, hail", "Orage et grêle" };

        public static void Translate(string folder)
        {
            string file = Path.Combine(folder, "runtime.js");
            if (!File.Exists(file)) return;
            string text = File.ReadAllText(file, Encoding.UTF8);
            if (text.IndexOf("DHRuntime") < 0) return;
            var sb = new StringBuilder(text);
            for (int i = 0; i < Lists.Length; i += 2) sb.Replace(Lists[i], Lists[i + 1]);
            for (int i = 0; i < Weather.Length; i += 3)
                foreach (var before in new[] { "{", "," })
                    sb.Replace(before + Weather[i] + ":\"" + Weather[i + 1] + "\"", before + Weather[i] + ":\"" + Weather[i + 2] + "\"");
            // BOM : sans lui, une page sans jeu de caractères déclaré abîmerait les accents.
            File.WriteAllText(file, sb.ToString(), new UTF8Encoding(true));
        }
    }
}
