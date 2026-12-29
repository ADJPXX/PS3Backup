using System.Text.RegularExpressions;

namespace PS3Backup;

internal static class NomeJogo
{
    internal static string? Normalizar(string? nome)
    {
        if (string.IsNullOrWhiteSpace(nome) || nome.Contains('\uFFFD'))
            return null;
        var texto = nome.Normalize().Replace('®', ' ').Replace('™', ' ').Replace(":", " - ");
        texto = Regex.Replace(texto, @"\s+", " ").Trim();
        texto = Regex.Replace(texto, @"\s*\(backup\)$", "", RegexOptions.IgnoreCase).Trim();
        if (texto.Equals("Grand Theft Auto IV", StringComparison.OrdinalIgnoreCase))
            return "GTA IV";
        if (texto.Length > 96)
            texto = texto[..(char.IsHighSurrogate(texto[95]) ? 95 : 96)];
        var titulo = WebManParser.LimparNomeLocal(texto, titulo: true);
        if (titulo is "" or "_" || titulo.EndsWith(HistoricoSave.SufixoMigracao, StringComparison.OrdinalIgnoreCase))
            return null;
        return titulo;
    }
}
