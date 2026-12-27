using HtmlAgilityPack;

namespace PS3Backup;

internal sealed record ItemWebMan(Uri Url, string Nome, bool Pasta);

internal static class WebManParser
{
    private static readonly HashSet<string> Comandos = new(StringComparer.OrdinalIgnoreCase)
    {
        "copy.ps3", "mount.ps3", "stat.ps3", "edit.ps3", "delete.ps3", "cut.ps3", "cpy.ps3",
        "shutdown.ps3", "restart.ps3", "refresh.ps3", "extgd.ps3", "mkdir.ps3", "index.ps3",
        "games.ps3", "setup.ps3", "cpursx.ps3", "home.ps3mapi"
    };

    public static IEnumerable<ItemWebMan> Listar(string html, Uri urlAtual, Uri raiz,
        bool confirmarWebMan = false)
    {
        var documento = new HtmlDocument { OptionFixNestedTags = true };
        documento.LoadHtml(html);

        var baseHref = documento.DocumentNode.SelectSingleNode("//head//base[@href]");
        var baseUri = urlAtual;
        if (baseHref != null && !Uri.TryCreate(urlAtual, LerHref(baseHref), out baseUri))
            throw new InvalidDataException("A página contém um endereço base inválido.");

        var tabela = documento.DocumentNode.SelectSingleNode("//table[@id='files']")
            ?? throw new InvalidDataException("Resposta do webMAN sem a tabela de arquivos.");

        if (confirmarWebMan && !html.Contains("webMAN", StringComparison.OrdinalIgnoreCase)
            && (baseHref == null || LerHref(baseHref).Length == 0 || baseUri != urlAtual))
            throw new InvalidDataException("Não foi possível confirmar o webMAN neste endereço.");

        var colunas = tabela.SelectNodes("./tr/td[1] | ./tbody/tr/td[1]");
        if (colunas == null)
            yield break;

        foreach (var coluna in colunas)
        {
            // Só a primeira célula pode fornecer arquivos, inclusive no formato sem classe "w".
            foreach (var link in coluna.Descendants("a").Where(a => a.Attributes["href"] != null))
            {
                var href = LerHref(link);
                if (href is "" or "." or ".." or "./" or "../" ||
                    HtmlEntity.DeEntitize(link.InnerText).Trim() is "." or ".." ||
                    !Uri.TryCreate(baseUri, href, out var destino) || !NoEscopo(raiz, destino))
                    continue;

                bool pasta = link.HasClass("d") || (!link.HasClass("w") && coluna.HasClass("d"));
                if (!pasta && destino.AbsolutePath.EndsWith('/'))
                    continue;

                if (pasta && !destino.AbsolutePath.EndsWith('/'))
                    destino = new Uri(destino.AbsoluteUri + "/");

                if (destino == raiz || destino == urlAtual)
                    continue;

                yield return new ItemWebMan(destino, NomeLocal(destino), pasta);
            }
        }
    }

    private static string LerHref(HtmlNode link) =>
        HtmlEntity.DeEntitize(link.GetAttributeValue("href", "")).Trim();

    public static bool NoEscopo(Uri raiz, Uri destino)
    {
        if (!raiz.AbsolutePath.EndsWith('/') || !destino.IsAbsoluteUri ||
            destino.Scheme != raiz.Scheme || destino.Host != raiz.Host ||
            destino.Port != raiz.Port || destino.UserInfo != "" || destino.Query != "" || destino.Fragment != "" ||
            !destino.AbsolutePath.StartsWith(raiz.AbsolutePath, StringComparison.Ordinal))
            return false;

        // A raiz termina em '/'. Rejeita também comandos relativos e separadores codificados.
        foreach (var segmento in destino.AbsolutePath.Split('/'))
        {
            var nome = Uri.UnescapeDataString(segmento);
            if (nome is "." or ".." || nome.IndexOfAny(['/', '\\', '\0']) >= 0 || Comandos.Contains(nome))
                return false;
        }
        return true;
    }

    public static string NomeLocal(Uri destino)
    {
        var caminho = destino.AbsolutePath.TrimEnd('/');
        var nome = Uri.UnescapeDataString(caminho[(caminho.LastIndexOf('/') + 1)..]);
        var limpo = new string(nome.Where(c => c >= ' ' && !"<>:\"/\\|?*".Contains(c)).ToArray())
            .TrimEnd(' ', '.');

        // Nomes de dispositivos continuam reservados no Windows mesmo com extensão.
        var dispositivo = limpo.Split('.')[0].TrimEnd().ToUpperInvariant();
        if (dispositivo is "CON" or "PRN" or "AUX" or "NUL" ||
            dispositivo.Length == 4 && (dispositivo.StartsWith("COM") || dispositivo.StartsWith("LPT")) &&
            "123456789¹²³".Contains(dispositivo[3]))
            return "_" + limpo;

        return limpo.Length == 0 ? "_" : limpo;
    }
}
