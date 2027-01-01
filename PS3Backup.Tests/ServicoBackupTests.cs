using System.Net;
using Xunit;

namespace PS3Backup.Tests;

public sealed class ServicoBackupTests : IDisposable
{
    private const string Save = "/dev_hdd0/home/00000006/savedata/";
    private const string Trophy = "/dev_hdd0/home/00000006/trophy/";
    private const string WebMan = "/dev_hdd0/tmp/wm_config.bin";
    private readonly DirectoryInfo _pasta = Directory.CreateTempSubdirectory("PS3BackupTests-");
    private readonly List<string> _pedidos = [];

    [Fact]
    public async Task PercorrePastasEmSequenciaSemLoopsNemExecutarComandos()
    {
        var resumo = await ExecutarAsync(rota => rota switch
        {
            Save => Listagem("""
                <tr><td><a class="d" href="Jogo">...</a></td><td><a href="/copy.ps3">Copy</a></td></tr>
                <tr><td><a class="d" href="/mount.ps3/teste">Mount</a></td></tr>
                <tr><td><a class="w" href="http://externo/teste">Outro servidor</a></td></tr>
                """),
            Save + "Jogo/" => Listagem("""
                <tr><td><a class="w" href="PARAM.SFO">...</a></td></tr>
                <tr><td><a class="d" href="Dados/">...</a></td></tr>
                <tr><td><a class="d" href="../Outro/">...</a></td></tr>
                """),
            Save + "Jogo/PARAM.SFO" => new HttpResponseMessage { Content = new ByteArrayContent(SaveSimulado.Sfo()) },
            Save + "Jogo/Dados/" => Listagem("""
                <tr><td><a class="d" href="../">..</a></td></tr>
                <tr><td><a class="d" href=".././">Voltar</a></td></tr>
                <tr><td><a class="w ps3" href="PARAM.SFO">PAR...</a></td></tr>
                """),
            Save + "Jogo/Dados/PARAM.SFO" => Arquivo("save"),
            Trophy => Listagem("""<tr><td><a class="d" href="NPWR/">...</a></td></tr>"""),
            Trophy + "NPWR/" => Listagem("""<tr><td><a href="TROPUSR.DAT">...</a></td></tr>"""),
            Trophy + "NPWR/TROPUSR.DAT" => Arquivo("trofeu"),
            "/dev_hdd0/tmp/" => Listagem(""),
            WebMan => Arquivo("wm"),
            _ => throw new InvalidOperationException(rota)
        });

        Assert.Equal([Save, Save + "Jogo/", Save + "Jogo/Dados/",
            Save + "Jogo/", Save + "Jogo/Dados/", Save + "Jogo/PARAM.SFO", Save + "Jogo/Dados/PARAM.SFO",
            Save + "Jogo/", Save + "Jogo/Dados/",
            Trophy, Trophy + "NPWR/", Trophy + "NPWR/TROPUSR.DAT", "/dev_hdd0/tmp/", WebMan,
            "/dev_hdd0/tmp/", Trophy, Trophy + "NPWR/", Save, Save + "Jogo/", Save + "Jogo/Dados/"], _pedidos);
        Assert.Equal(["Save", "Trophy", "WebMan"], _pasta.GetDirectories().Select(d => d.Name).Order());
        var versao = Assert.Single(Directory.GetDirectories(Path.Combine(_pasta.FullName, "Save", "ABC", "Jogo")));
        Assert.Equal("save", File.ReadAllText(Path.Combine(versao, "Dados", "PARAM.SFO")));
        Assert.Equal("trofeu", Ler("Trophy/NPWR/TROPUSR.DAT"));
        Assert.Equal("wm", Ler("WebMan/wm_config.bin"));
        Assert.Equal(4, _pasta.GetFiles("COMO RESTAURAR.txt", SearchOption.AllDirectories).Length);
        Assert.Contains("DD_MM_AAAA - HH_MM_SS", Ler("Save/ABC/COMO RESTAURAR.txt"));
        var guia = Ler("Save/ABC/Jogo/COMO RESTAURAR.txt");
        Assert.Contains(Save + "Jogo/", guia);
        Assert.Contains(@"PS3\SAVEDATA\Jogo\PARAM.SFO", guia);
        Assert.Contains("FileZilla", guia);
        Assert.Contains("WinSCP", guia);
        Assert.False(File.Exists(Path.Combine(versao, "COMO RESTAURAR.txt")));
        Assert.Contains(Trophy, Ler("Trophy/COMO RESTAURAR.txt"));
        Assert.Contains(WebMan, Ler("WebMan/COMO RESTAURAR.txt"));
        Assert.Equal((4, 0, 12L + SaveSimulado.Sfo().Length), (resumo.Arquivos, resumo.Falhas, resumo.Bytes));
    }

    [Fact]
    public async Task SeparaPerfisESalvaConfiguracaoUmaVez()
    {
        var resumo = await ExecutarAsync(rota => rota.EndsWith('/')
            ? Listagem("""<tr><td><a class="w" href="mesmo.bin">...</a></td></tr>""")
            : Arquivo(rota), ["00000006", "00000007"]);

        foreach (var id in new[] { "00000006", "00000007" })
        {
            Assert.Equal($"/dev_hdd0/home/{id}/savedata/mesmo.bin", Ler($"Save/{id}/mesmo.bin"));
            Assert.Equal($"/dev_hdd0/home/{id}/trophy/mesmo.bin", Ler($"Trophy/{id}/mesmo.bin"));
            Assert.Contains($@"Trophy\{id}\  ->  /dev_hdd0/home/{id}/trophy/", Ler("Trophy/COMO RESTAURAR.txt"));
        }
        Assert.Equal(WebMan, Ler("WebMan/wm_config.bin"));
        Assert.Equal(5, resumo.Arquivos);
        Assert.Equal(0, resumo.Falhas);
    }

    [Fact]
    public async Task DownloadIncompletoPreservaBackupELimpaTemporariosMesmoComNovaTentativa()
    {
        GravarAnterior();
        var resumo = await ExecutarAsync(rota =>
        {
            if (rota == Save)
                return Listagem("""
                    <tr><td><a href="antigo.bin"></a></td></tr>
                    <tr><td><a href="novo.bin"></a></td></tr>
                    """);
            if (rota == Save + "antigo.bin")
            {
                var parcial = Arquivo("incompleto");
                parcial.Content.Headers.ContentLength = 999;
                return parcial;
            }
            return rota == Trophy ? new HttpResponseMessage(HttpStatusCode.NotFound) : Arquivo("ok");
        });

        Assert.Equal("anterior", Ler("Save/antigo.bin"));
        Assert.Empty(_pasta.GetFiles("*.tmp", SearchOption.AllDirectories));
        Assert.Equal(2, _pedidos.Count(p => p == Save + "antigo.bin"));
        Assert.Equal(1, _pedidos.Count(p => p == Trophy));
        Assert.True(Directory.Exists(Path.Combine(_pasta.FullName, "Trophy")));
        Assert.Equal("ok", Ler("Save/novo.bin"));
        Assert.Equal("ok", Ler("WebMan/wm_config.bin"));
        Assert.Equal((2, 2, 4L), (resumo.Arquivos, resumo.Falhas, resumo.Bytes));
    }

    [Fact]
    public async Task RepeteErroTransitorioESubstituiArquivoSomenteAposSucesso()
    {
        GravarAnterior();
        int tentativas = 0;
        var resumo = await ExecutarAsync(rota => rota switch
        {
            Save => Listagem("""<tr><td><a href="antigo.bin"></a></td></tr>"""),
            Save + "antigo.bin" when ++tentativas == 1 => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
            Trophy => Listagem(""),
            _ => Arquivo("completo")
        });

        Assert.Equal(2, tentativas);
        Assert.Equal(EstadoMonitoramento.Lento, resumo.Monitoramento);
        Assert.Equal("completo", Ler("Save/antigo.bin"));
        Assert.Equal(0, resumo.Falhas);
    }

    [Fact]
    public async Task ArquivoBloqueadoNaoInterrompeDemaisCategorias()
    {
        GravarAnterior();
        using (File.Open(Path.Combine(_pasta.FullName, "Save", "antigo.bin"), FileMode.Open,
                   FileAccess.Read, FileShare.None))
        {
            var resumo = await ExecutarAsync(rota => rota switch
            {
                Save => Listagem("""<tr><td><a href="antigo.bin"></a></td></tr>"""),
                Trophy => Listagem(""),
                _ => Arquivo("novo")
            });

            Assert.Equal((1, 1, 4L), (resumo.Arquivos, resumo.Falhas, resumo.Bytes));
            Assert.Equal(1, _pedidos.Count(p => p == Save + "antigo.bin"));
        }
        Assert.Equal("anterior", Ler("Save/antigo.bin"));
        Assert.Equal("novo", Ler("WebMan/wm_config.bin"));
        Assert.Empty(_pasta.GetFiles("*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task ContinuaAposListagemComCodificacaoInvalida()
    {
        var invalida = Listagem("");
        invalida.Content.Headers.ContentType!.CharSet = "codificacao-inexistente";
        var resumo = await ExecutarAsync(rota => rota switch
        {
            Save => Listagem("""<tr><td><a class="d" href="ruim/">...</a></td></tr>"""),
            Save + "ruim/" => invalida,
            Trophy => Listagem("""<tr><td><a href="ok.dat">...</a></td></tr>"""),
            "/dev_hdd0/tmp/" => Listagem(""),
            _ => Arquivo("ok")
        });

        Assert.Equal(1, resumo.Falhas);
        Assert.Equal("ok", Ler("Trophy/ok.dat"));
        Assert.Equal("ok", Ler("WebMan/wm_config.bin"));
    }

    [Fact]
    public async Task RespostaHtmlNaoSubstituiArquivoBinario()
    {
        GravarAnterior();
        var resumo = await ExecutarAsync(rota => rota switch
        {
            Save => Listagem("""<tr><td><a href="antigo.bin"></a></td></tr>"""),
            Save + "antigo.bin" => new HttpResponseMessage
            {
                Content = new StringContent("<html>Erro</html>", System.Text.Encoding.UTF8, "text/html")
            },
            Trophy => Listagem(""),
            _ => Arquivo("ok")
        });
        Assert.Equal("anterior", Ler("Save/antigo.bin"));
        Assert.Equal(1, resumo.Falhas);
    }

    [Fact]
    public async Task FalhaAoPersistirIndiceEvitaRepetirDownloadsLogoEmSeguida()
    {
        _pasta.CreateSubdirectory(".ps3backup.json");
        var resumo = await ExecutarAsync(rota => rota switch
        {
            Save or Trophy => Listagem(""),
            "/dev_hdd0/tmp/" => Listagem("<tr><td><a class='w' href='wm_config.bin'>wm</a></td>" +
                                         "<td>2 b</td><td>30-Aug-2025 10:00</td></tr>"),
            _ => Arquivo("wm")
        });

        Assert.Equal(1, resumo.Falhas);
        Assert.Equal(EstadoMonitoramento.Indisponivel, resumo.Monitoramento);
        Assert.Equal("wm", Ler("WebMan/wm_config.bin"));
        Assert.Empty(_pasta.GetFiles("*.tmp"));
    }

    [Fact]
    public async Task Ps3OfflineInterrompeAntesDeAlterarDestino()
    {
        GravarAnterior();
        var resumo = await ExecutarAsync(_ => throw new HttpRequestException("Sem conexão"));
        Assert.Equal([Save, Save], _pedidos);
        Assert.Equal(EstadoMonitoramento.Indisponivel, resumo.Monitoramento);
        Assert.Equal("anterior", Ler("Save/antigo.bin"));
        Assert.Single(_pasta.GetDirectories());
        Assert.Equal((0, 1, 0L), (resumo.Arquivos, resumo.Falhas, resumo.Bytes));
    }

    private async Task<ResumoBackup> ExecutarAsync(Func<string, HttpResponseMessage> responder,
        string[]? perfis = null)
    {
        using var http = new HttpClient(new ServidorSimulado(url =>
        {
            Assert.Equal("http://ps3", url.GetLeftPart(UriPartial.Authority));
            _pedidos.Add(url.PathAndQuery);
            return responder(url.PathAndQuery);
        }));
        var config = new Configuracao
        {
            EnderecoPS3 = new Uri("http://ps3"),
            PastaRaiz = _pasta.FullName,
            Perfis = perfis ?? ["00000006"],
            TimeoutSegundos = 30,
            IncluirXmbEXmlhost = false,
            ArquivosWebMan = [WebMan]
        };
        var resumo = new ResumoBackup();
        var cliente = new ClienteWebMan(http, TimeSpan.FromSeconds(config.TimeoutSegundos), intervaloListagemMs: 0);
        await new ServicoBackup(config, cliente, resumo).ExecutarAsync(CancellationToken.None);
        return resumo;
    }

    private sealed class ServidorSimulado(Func<Uri, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage pedido, CancellationToken token) =>
            Task.FromResult(responder(pedido.RequestUri!));
    }

    private static HttpResponseMessage Listagem(string linhas) =>
        new() { Content = new StringContent($"<table id='files'>{linhas}</table>") };

    private static HttpResponseMessage Arquivo(string texto) => new() { Content = new StringContent(texto) };

    private string Ler(string caminho) => File.ReadAllText(Path.Combine(_pasta.FullName, caminho));

    private void GravarAnterior()
    {
        _pasta.CreateSubdirectory("Save");
        File.WriteAllText(Path.Combine(_pasta.FullName, "Save", "antigo.bin"), "anterior");
    }

    public void Dispose() => _pasta.Delete(recursive: true);
}
