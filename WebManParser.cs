using System.Globalization;
using System.Text.RegularExpressions;
using HtmlAgilityPack;

namespace PS3Backup;

internal sealed record ItemWebMan(Uri Url, string Nome, bool Pasta,
    long? Tamanho = null, DateTime? Modificado = null);

internal static class WebManParser
{
    private static readonly string[] FormatosData = ["d-MMM-yyyy HH:mm", "d-MMM-yyyy HH:mm:ss"];
    private static readonly HashSet<string> Comandos = new(StringComparer.OrdinalIgnoreCase)
    {
        "copy.ps3", "mount.ps3", "stat.ps3", "edit.ps3", "delete.ps3", "cut.ps3", "cpy.ps3",
        "shutdown.ps3", "restart.ps3", "refresh.ps3", "extgd.ps3", "mkdir.ps3", "index.ps3",
        "games.ps3", "setup.ps3", "cpursx.ps3", "home.ps3mapi"
    };

    public static IEnumerable<ItemWebMan> Listar(string html, Uri urlAtual, Uri raiz,
        bool confirmarWebMan = false)
    {
        var documento = new HtmlAgilityPack.HtmlDocument { OptionFixNestedTags = true, OptionMaxNestedChildNodes = 256 };
        try
        {
            documento.LoadHtml(html);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException || ex.GetType() == typeof(Exception))
        {
            // O HtmlAgilityPack lança Exception ao atingir o limite de aninhamento.
            throw new InvalidDataException("Listagem inválida ou com aninhamento excessivo.", ex);
        }

        var baseHref = documento.DocumentNode.SelectSingleNode("//head//base[@href]");
        var baseUri = urlAtual;
        if (baseHref != null && !Uri.TryCreate(urlAtual, LerHref(baseHref), out baseUri))
            throw new InvalidDataException("A página contém um endereço base inválido.");

        var tabela = documento.DocumentNode.SelectSingleNode("//table[@id='files']")
            ?? throw new InvalidDataException("Resposta do webMAN sem a tabela de arquivos.");

        // O nome de um arquivo na tabela não identifica o servidor encontrado.
        if (confirmarWebMan && !html.AsSpan(0, tabela.StreamPosition).Contains("webMAN", StringComparison.OrdinalIgnoreCase)
            && (baseHref == null || LerHref(baseHref).Length == 0 || baseUri != urlAtual))
            throw new InvalidDataException("Não foi possível confirmar o webMAN neste endereço.");

        // td[1] também selecionaria a segunda coluna de uma linha iniciada com th.
        var colunas = tabela.SelectNodes("./tr/*[1][self::td] | ./tbody/tr/*[1][self::td]");
        if (colunas == null)
            yield break;

        foreach (var coluna in colunas)
        {
            // Só a primeira célula pode fornecer arquivos, inclusive no formato sem classe "w".
            foreach (var link in coluna.Descendants("a").Where(a => a.Attributes["href"] != null))
            {
                if (link.Ancestors("table").FirstOrDefault() != tabela)
                    continue;

                var href = LerHref(link);
                if (href is "" or "." or ".." or "./" or "../" ||
                    HtmlEntity.DeEntitize(link.InnerText).Trim() is "." or ".." ||
                    !Uri.TryCreate(baseUri, href, out var destino) || !NoEscopo(raiz, destino))
                    continue;

                bool pasta = link.HasClass("d") || (!link.HasClass("w") && coluna.HasClass("d"));
                if (!pasta && destino.AbsolutePath.EndsWith('/'))
                    continue;

                if (pasta && !destino.AbsolutePath.EndsWith('/') &&
                    !Uri.TryCreate(destino.AbsoluteUri + "/", UriKind.Absolute, out destino))
                    continue;

                if (destino == raiz || destino == urlAtual)
                    continue;

                var linha = coluna.ParentNode;
                if (linha == null)
                    continue;
                yield return new ItemWebMan(destino, NomeLocal(destino), pasta,
                    pasta ? null : LerTamanho(linha), pasta ? null : LerData(linha));
            }
        }
    }

    private static long? LerTamanho(HtmlNode linha)
    {
        // O webMAN arredonda KB/MB na tela. O title costuma trazer os bytes exatos.
        // Apenas metadados são lidos aqui, nunca os href das colunas auxiliares.
        var celula = linha.SelectSingleNode("./td[2]");
        if (celula == null)
            return null;

        return ExtrairBytes(celula.GetAttributeValue("title", "")) ??
               ExtrairBytes(celula.SelectSingleNode(".//*[@title]")?.GetAttributeValue("title", "")) ??
               ExtrairBytes(celula.SelectSingleNode("./*[1]")?.InnerText) ??
               ExtrairBytes(celula.InnerText);
    }

    private static long? ExtrairBytes(string? valor)
    {
        if (string.IsNullOrWhiteSpace(valor))
            return null;

        var resultado = Regex.Match(HtmlEntity.DeEntitize(valor), @"^\s*([0-9]+(?:[,.][0-9]{3})*)\s+(?:b|bytes)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return resultado.Success && long.TryParse(resultado.Groups[1].Value.Replace(",", "").Replace(".", ""),
            NumberStyles.None, CultureInfo.InvariantCulture, out var bytes) ? bytes : null;
    }

    private static DateTime? LerData(HtmlNode linha)
    {
        var texto = linha.SelectSingleNode("./td[3]")?.InnerText;
        if (string.IsNullOrWhiteSpace(texto))
            return null;
        return DateTime.TryParseExact(HtmlEntity.DeEntitize(texto).Replace('\u00a0', ' ').Trim(),
            FormatosData, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var data) ? data : null;
    }

    private static string LerHref(HtmlNode link) =>
        HtmlEntity.DeEntitize(link.GetAttributeValue("href", "")).Trim();

    public static bool NoEscopo(Uri raiz, Uri destino)
    {
        if (!raiz.IsAbsoluteUri || !raiz.AbsolutePath.EndsWith('/') || !destino.IsAbsoluteUri ||
            destino.Scheme != raiz.Scheme || destino.Host != raiz.Host ||
            destino.Port != raiz.Port || destino.UserInfo != "" || destino.Query != "" || destino.Fragment != "" ||
            destino.AbsolutePath.Contains("//", StringComparison.Ordinal) ||
            !destino.AbsolutePath.StartsWith(raiz.AbsolutePath, StringComparison.Ordinal))
            return false;

        // A raiz termina em '/'. Rejeita também comandos relativos e separadores codificados.
        foreach (var segmento in destino.AbsolutePath.Split('/'))
        {
            var nome = segmento;
            // Confere ainda as formas duplamente codificadas sem alterar o nome do arquivo.
            for (int nivel = 0; ; nivel++)
            {
                int fim = nome.AsSpan().IndexOfAny('?', '#', ';');
                if (nome is "." or ".." || nome.AsSpan().IndexOfAny('/', '\\', '\0') >= 0 ||
                    Comandos.Contains(fim < 0 ? nome : nome[..fim]))
                    return false;
                if (!nome.Contains('%'))
                    break;
                var decodificado = Uri.UnescapeDataString(nome);
                if (decodificado == nome)
                    break;
                if (nivel == 3)
                    return false;
                nome = decodificado;
            }
        }
        return true;
    }

    public static string NomeLocal(Uri destino)
    {
        var caminho = destino.AbsolutePath.TrimEnd('/');
        var nome = Uri.UnescapeDataString(caminho[(caminho.LastIndexOf('/') + 1)..]);
        return LimparNomeLocal(nome);
    }

    internal static string LimparNomeLocal(string nome, bool titulo = false)
    {
        var limpo = new string(nome.Where(c => c >= ' ' && !"<>:\"/\\|?*".Contains(c)).ToArray())
            .TrimEnd(' ', '.');
        if (titulo)
            limpo = limpo.TrimStart();

        // Nomes de dispositivos continuam reservados no Windows mesmo com extensão.
        var dispositivo = limpo.Split('.')[0].TrimEnd().ToUpperInvariant();
        if (dispositivo is "CON" or "PRN" or "AUX" or "NUL" ||
            dispositivo.Length == 4 && (dispositivo.StartsWith("COM") || dispositivo.StartsWith("LPT")) &&
            "123456789¹²³".Contains(dispositivo[3]))
            return "_" + limpo;

        return limpo.Length == 0 ? "_" : limpo;
    }
}
