using Xunit;

namespace PS3Backup.Tests;

public class WebManParserTests
{
    private static readonly Uri Raiz = new("http://ps3:8080/dev_hdd0/home/00000006/savedata/");

    [Fact]
    public void ResolveBaseRelativaELinksAbsolutosMesmoComTextoTruncado()
    {
        const string html = """
            <head><base href="../Jogos/"></head>
            <a href="fora.bin"></a>
            <table id="files"><tbody>
              <tr><td><a class="d ps3" href="BLES%200123">BLE...</a></td><td><a class="w" href="outro.bin"></a></td></tr>
              <tr><td><a class="w cfg" href="Caf%C3%A9%20&amp;%20Dados.bin">Caf...</a></td></tr>
              <tr><td><a class="w ps3" href="http://ps3:8080/dev_hdd0/home/00000006/savedata/PARAM.SFO">...</a></td></tr>
              <tr><td><a href="sem-classe.dat"></a></td></tr>
            </tbody></table>
            <table><tr><td><a class="d" href="fora/"></a></td></tr></table>
            """;

        var itens = WebManParser.Listar(html, new Uri(Raiz, "origem/"), Raiz).ToArray();

        Assert.Equal(4, itens.Length);
        Assert.Equal(new ItemWebMan(new Uri(Raiz, "Jogos/BLES%200123/"), "BLES 0123", true), itens[0]);
        Assert.Equal(new ItemWebMan(new Uri(Raiz, "Jogos/Caf%C3%A9%20&%20Dados.bin"), "Café & Dados.bin", false), itens[1]);
        Assert.Equal(new ItemWebMan(new Uri(Raiz, "PARAM.SFO"), "PARAM.SFO", false), itens[2]);
        Assert.Equal(new ItemWebMan(new Uri(Raiz, "Jogos/sem-classe.dat"), "sem-classe.dat", false), itens[3]);
    }

    [Fact]
    public void RespeitaBaseAbsolutaEClassesNaPrimeiraCelula()
    {
        var html = $"""
            <html><head><base href="{Raiz}sub/"></head><body>
            <table id="files">
              <tr><td class="d"><a href="pasta/">...</a></td></tr>
              <tr><td class="w cfg"><a href="arquivo">...</a></td></tr>
              <tr><td></td><td><a class="w" href="nao.bin"></a></td></tr>
            </table></body></html>
            """;
        Assert.Equal([
            new ItemWebMan(new Uri(Raiz, "sub/pasta/"), "pasta", true),
            new ItemWebMan(new Uri(Raiz, "sub/arquivo"), "arquivo", false)
        ], WebManParser.Listar(html, Raiz, Raiz));
    }

    [Fact]
    public void IgnoraSegundaColunaMesmoQuandoAPrimeiraForCabecalho()
    {
        const string html = """
            <table id="files"><tbody>
              <tr><th>Nome</th><td><a class="w" href="auxiliar.bin">outro</a></td></tr>
              <tr><th>Nome</th><td><a href="outro.bin">...</a></td></tr>
              <tr><td><a href="dados.bin">...</a></td></tr>
            </tbody></table>
            """;
        var item = Assert.Single(WebManParser.Listar(html, Raiz, Raiz));
        Assert.Equal("dados.bin", item.Nome);
    }

    [Fact]
    public void UsaBytesExatosDoTituloDaCelulaMesmoComTamanhoArredondado()
    {
        const string html = """
            <table id="files">
              <tr><td><a href="dados.bin">...</a></td><td title="14,214 bytes">13 KB</td></tr>
              <tr><td><a href="icone.png">...</a></td>
                <td title="Tamanho"><a href="/copy.ps3" title="2,200 b">2 KB</a></td></tr>
            </table>
            """;
        var itens = WebManParser.Listar(html, Raiz, Raiz).ToList();
        Assert.Equal(2, itens.Count);
        Assert.Equal(14214L, itens[0].Tamanho);
        Assert.Equal(2200L, itens[1].Tamanho);
    }

    [Fact]
    public void IgnoraLinksDeTabelasInternasEPreservaLinksEmSpan()
    {
        const string html = """
            <table id="files"><tr><td>
              <span><a class="w cfg" href="arquivo.bin">...</a></span>
              <table><tr><td><a class="d" href="outra/">outra</a></td>
              <td><a href="auxiliar.bin">auxiliar</a></td></tr></table>
            </td></tr></table>
            """;

        var item = Assert.Single(WebManParser.Listar(html, Raiz, Raiz));
        Assert.Equal("arquivo.bin", item.Nome);
    }

    [Fact]
    public void BloqueiaComandosNaPrimeiraColunaComOuSemClasse()
    {
        string[] comandos = [
            "copy.ps3", "mount.ps3", "stat.ps3", "edit.ps3", "delete.ps3", "cut.ps3", "cpy.ps3",
            "shutdown.ps3", "restart.ps3", "refresh.ps3", "extgd.ps3", "mkdir.ps3", "index.ps3",
            "games.ps3", "setup.ps3", "cpursx.ps3", "home.ps3mapi"
        ];
        foreach (var comando in comandos)
        {
            var html = $"""
                <table id="files">
                <tr><td><a href="/{comando}{Raiz.AbsolutePath}teste"></a></td></tr>
                <tr><td><a class="w" href="{comando}"></a></td></tr>
                <tr><td><a class="d" href="{comando.ToUpperInvariant()}/teste"></a></td></tr>
                </table>
                """;
            Assert.Empty(WebManParser.Listar(html, Raiz, Raiz));
        }
    }

    [Theory]
    [InlineData(".")]
    [InlineData("../")]
    [InlineData("/dev_hdd0/home/00000006/savedata2/")]
    [InlineData("/dev_hdd0/home/00000006/trophy/")]
    [InlineData("//externo:8080/dev_hdd0/home/00000006/savedata/sub")]
    [InlineData("https://ps3:8080/dev_hdd0/home/00000006/savedata/sub")]
    [InlineData("http://ps3/dev_hdd0/home/00000006/savedata/sub")]
    [InlineData("%2e%2e%2fmount.ps3")]
    [InlineData("%252e%252e%252fmount.ps3")]
    [InlineData("copy%252eps3/teste")]
    [InlineData("mount.ps3%3Fteste")]
    [InlineData("shutdown.ps3%23teste")]
    [InlineData("pasta//")]
    [InlineData("copy%2eps3/teste")]
    [InlineData("a?op=/shutdown.ps3")]
    [InlineData("javascript:alert(1)")]
    public void IgnoraNavegacaoEEnderecosForaDoEscopo(string href)
    {
        var html = $"""<table id="files"><tr><td><a class="d" href="{href}"></a></td></tr></table>""";
        Assert.Empty(WebManParser.Listar(html, Raiz, Raiz));
    }

    [Theory]
    [InlineData("a%3Ab%2A%22%3C%3E%3F%7C.%20.", "ab")]
    [InlineData("CON.bin", "_CON.bin")]
    [InlineData("lpt1", "_lpt1")]
    [InlineData("NOME%20COM%20ESPA%C3%87O/", "NOME COM ESPAÇO")]
    public void SanitizaNomePeloUltimoSegmentoDaUrl(string endereco, string esperado)
    {
        Assert.Equal(esperado, WebManParser.NomeLocal(new Uri(Raiz, endereco)));
    }

    [Fact]
    public void NomeDoArquivoNaoComprovaQueOServidorEhWebMan()
    {
        const string html = "<table id='files'><tr><td><a href='webMAN.txt'>webMAN</a></td></tr></table>";
        Assert.Throws<InvalidDataException>(() => WebManParser.Listar(html, Raiz, Raiz, true).ToList());
    }

    [Fact]
    public void ReconheceMetadadosComEspacosNaoSeparaveisEPreservaPercentualLiteral()
    {
        const string html = """
            <table id='files'><tr>
            <td><a href='100%25.dat'>...</a></td><td>1,234&nbsp;Bytes</td>
            <td>21-Dec-2026&nbsp;17:02:53&nbsp;</td>
            </tr></table>
            """;
        var item = Assert.Single(WebManParser.Listar(html, Raiz, Raiz));
        Assert.Equal("100%.dat", item.Nome);
        Assert.Equal(1234L, item.Tamanho);
        Assert.Equal(new DateTime(2026, 12, 21, 17, 2, 53), item.Modificado);
    }

    [Fact]
    public void ProfundidadeExcessivaInvalidaSomenteAListagem()
    {
        string html = "<table id='files'><tr><td>" + string.Concat(Enumerable.Repeat("<span>", 300)) +
            "<a href='arquivo.bin'>teste</a>" + string.Concat(Enumerable.Repeat("</span>", 300)) +
            "</td></tr></table>";
        Assert.Throws<InvalidDataException>(() => WebManParser.Listar(html, Raiz, Raiz).ToList());
    }
}
