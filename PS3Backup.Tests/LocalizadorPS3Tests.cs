using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace PS3Backup.Tests;

public sealed class LocalizadorPS3Tests : IDisposable
{
    private const string Antigo = "192.168.18.106";
    private const string Novo = "192.168.18.108";
    private const string Save = "/dev_hdd0/home/00000006/savedata/";
    private const string Trophy = "/dev_hdd0/home/00000006/trophy/";
    private const string WebMan = "/dev_hdd0/tmp/wm_config.bin";
    private readonly DirectoryInfo _pasta = Directory.CreateTempSubdirectory("PS3BackupIP-");
    private readonly List<Uri> _pedidos = [];
    private string Arquivo => Path.Combine(_pasta.FullName, "appsettings.json");

    public LocalizadorPS3Tests()
    {
        File.WriteAllText(Arquivo, JsonSerializer.Serialize(new
        {
            EnderecoPS3 = $"http://{Antigo}:8080",
            Perfis = new[] { "00000006" },
            PastaRaiz = Path.Combine(_pasta.FullName, "backup"),
            TimeoutSegundos = 10,
            IncluirXmbEXmlhost = false,
            ArquivosWebMan = new[] { WebMan },
            Extra = new { Descricao = "Preservar esta opção", Valor = 17 }
        }));
    }

    [Fact]
    public async Task PrimeiroUsoDescobreOIpEReutilizaOJsonCriado()
    {
        var arquivo = Path.Combine(_pasta.FullName, "primeiro-uso.json");
        var padrao = Configuracao.Carregar(arquivo);
        Assert.Equal(Antigo, padrao.EnderecoPS3.Host);
        // Redireciona apenas o destino para não tocar no backup real.
        var json = JsonNode.Parse(File.ReadAllText(arquivo))!;
        json["PastaRaiz"] = Path.Combine(_pasta.FullName, "destino");
        File.WriteAllText(arquivo, json.ToJsonString());
        using var http = new HttpClient(new Simulador(url =>
        {
            _pedidos.Add(url);
            return url.Host == Novo ? RespostaPS3(url) : Texto("Outro dispositivo");
        }));

        for (int ciclo = 0; ciclo < 2; ciclo++)
        {
            _pedidos.Clear();
            var config = Configuracao.Carregar(arquivo);
            var cliente = new ClienteWebMan(http, TimeSpan.FromSeconds(10), intervaloListagemMs: 0);
            var resumo = new ResumoBackup();
            await new ServicoBackup(config, cliente, resumo, [IPAddress.Parse(Novo)])
                .ExecutarAsync(CancellationToken.None);
            Assert.Equal(0, resumo.Falhas);
            Assert.Equal(ciclo == 0 ? Antigo : Novo, _pedidos[0].Host);
            Assert.Equal(Novo, Configuracao.Carregar(arquivo).EnderecoPS3.Host);
            var guia = Path.Combine(_pasta.FullName, "destino", "XMB", "dev_flash-xmb", GuiasRestauracao.Nome);
            Assert.Contains(Novo, File.ReadAllText(guia));
        }
    }

    [Fact]
    public async Task Ps3DisponivelNaoProcuraOutroEnderecoNemRegravaJson()
    {
        var original = File.ReadAllBytes(Arquivo);
        var resumo = await ExecutarAsync(url => RespostaPS3(url));

        Assert.Equal(0, resumo.Falhas);
        Assert.Equal(original, File.ReadAllBytes(Arquivo));
        Assert.All(_pedidos, url => Assert.Equal(Antigo, url.Host));
        Assert.Equal([Save, Save + "a.bin", Trophy, "/dev_hdd0/tmp/", WebMan, "/dev_hdd0/tmp/", Trophy, Save],
            _pedidos.Select(u => u.AbsolutePath));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DescobreSomenteWebManPreservaPortaEUsaNovoIpNoMesmoBackup(bool comBase)
    {
        var esperado = JsonNode.Parse(File.ReadAllText(Arquivo))!;
        esperado["EnderecoPS3"] = $"http://{Novo}:8080";
        var resumo = await ExecutarAsync(url => url.Host switch
        {
            Antigo => throw new HttpRequestException("Offline"),
            "192.168.18.107" => Texto("<html><table id='files'></table></html>"),
            Novo => RespostaPS3(url, comBase),
            _ => throw new InvalidOperationException("Deve parar ao encontrar o PS3")
        });

        Assert.Equal(0, resumo.Falhas);
        Assert.Equal(2, resumo.Arquivos);
        Assert.Equal([Antigo, Antigo, "192.168.18.107"], _pedidos.Take(3).Select(u => u.Host));
        Assert.All(_pedidos.Skip(3), pedido => Assert.Equal(Novo, pedido.Host));
        Assert.All(_pedidos, u => Assert.Equal(("http", 8080), (u.Scheme, u.Port)));
        Assert.Equal([Save, Save + "a.bin", Trophy, "/dev_hdd0/tmp/", WebMan, "/dev_hdd0/tmp/", Trophy, Save],
            _pedidos.Skip(3).Select(u => u.AbsolutePath));
        Assert.True(JsonNode.DeepEquals(esperado, JsonNode.Parse(File.ReadAllText(Arquivo))));
        Assert.Empty(_pasta.GetFiles("*.tmp"));
        Assert.Equal("save", File.ReadAllText(Path.Combine(_pasta.FullName, "backup/Save/a.bin")));
        Assert.Equal("wm", File.ReadAllText(Path.Combine(_pasta.FullName, "backup/WebMan/wm_config.bin")));

        _pedidos.Clear();
        await ExecutarAsync(url => RespostaPS3(url));
        Assert.All(_pedidos, url => Assert.Equal(Novo, url.Host));
    }

    [Fact]
    public async Task ProcuraNovoIpQuandoOutroDispositivoExibeTabelaGenericaNoIpSalvo()
    {
        var resumo = await ExecutarAsync(url => url.Host == Novo ? RespostaPS3(url)
            : Texto("<table id='files'><tr><td><a href='engano.bin'>outro servidor</a></td></tr></table>"));

        Assert.Equal(0, resumo.Falhas);
        Assert.Equal(Novo, Configuracao.Carregar(Arquivo).EnderecoPS3.Host);
        Assert.DoesNotContain(_pedidos, url => url.AbsolutePath.EndsWith("engano.bin"));
        Assert.Equal("save", File.ReadAllText(Path.Combine(_pasta.FullName, "backup/Save/a.bin")));
    }

    [Fact]
    public async Task EnderecoReatribuidoEOutrosServidoresNaoAlteramJsonNemIniciamBackup()
    {
        var original = File.ReadAllBytes(Arquivo);
        var resumo = await ExecutarAsync(url => url.Host switch
        {
            Antigo => Texto("<html>Página do roteador</html>"),
            "192.168.18.107" => Texto("webMAN sem tabela"),
            Novo => Texto("<head><base href='/outra/'></head><table id='files'></table>"),
            _ => new HttpResponseMessage(HttpStatusCode.Redirect)
        });

        Assert.Equal(1, resumo.Falhas);
        Assert.Equal(original, File.ReadAllBytes(Arquivo));
        Assert.Empty(_pasta.GetDirectories());
        Assert.DoesNotContain(_pedidos, url => url.AbsolutePath == WebMan);
    }

    [Fact]
    public async Task AusenciaDeSavesNaoMudaIpQuandoHaTrofeus()
    {
        var original = File.ReadAllBytes(Arquivo);
        var resumo = await ExecutarAsync(url => url.AbsolutePath == Save
            ? new HttpResponseMessage(HttpStatusCode.NotFound)
            : RespostaPS3(url));

        Assert.Equal(1, resumo.Falhas);
        Assert.Equal(1, resumo.Arquivos);
        Assert.All(_pedidos, url => Assert.Equal(Antigo, url.Host));
        Assert.Equal(original, File.ReadAllBytes(Arquivo));
    }

    [Fact]
    public async Task SemSavesNemTrofeusCopiaConfiguracaoDoConsoleConhecido()
    {
        var resumo = await ExecutarAsync(url => url.AbsolutePath == WebMan
            ? new HttpResponseMessage { Content = new ByteArrayContent([1, 2, 3])
                { Headers = { ContentType = new("application/octet-stream") } } }
            : new HttpResponseMessage(HttpStatusCode.NotFound));

        Assert.All(_pedidos, url => Assert.Equal(Antigo, url.Host));
        Assert.Equal(1, resumo.Arquivos);
        Assert.Equal(2, resumo.Falhas);
        Assert.Equal(Antigo, Configuracao.Carregar(Arquivo).EnderecoPS3.Host);
    }

    [Fact]
    public async Task NaoAtualizaEnderecoQuandoAConsultaForCancelada()
    {
        var original = File.ReadAllBytes(Arquivo);
        var config = Configuracao.Carregar(Arquivo);
        using var cancelar = new CancellationTokenSource();
        using var http = new HttpClient(new Simulador(url =>
        {
            if (url.Host == Antigo)
                return Texto("<html>Outro dispositivo</html>");
            cancelar.Cancel();
            return RespostaPS3(url);
        }));
        var cliente = new ClienteWebMan(http, TimeSpan.FromSeconds(10));
        var servico = new ServicoBackup(config, cliente, new ResumoBackup(), [IPAddress.Parse(Novo)]);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => servico.ExecutarAsync(cancelar.Token));
        Assert.Equal(original, File.ReadAllBytes(Arquivo));
        Assert.Empty(_pasta.GetDirectories());
    }

    [Fact]
    public async Task PreservaEdicaoManualDuranteBuscaEMantemBackupNoIpDetectado()
    {
        var resumo = await ExecutarAsync(url =>
        {
            if (url.Host != Novo)
                return Texto("<html>Outro dispositivo</html>");
            if (url.AbsolutePath == Save)
                File.WriteAllText(Arquivo, File.ReadAllText(Arquivo).Replace(Antigo, "192.168.18.200"));
            return RespostaPS3(url);
        });

        Assert.Equal("192.168.18.200", Configuracao.Carregar(Arquivo).EnderecoPS3.Host);
        Assert.Equal(2, resumo.Arquivos);
        Assert.Equal(1, resumo.Falhas);
        Assert.Empty(_pasta.GetFiles("*.tmp"));
    }

    [Fact]
    public void PriorizaVizinhosDoIpAnteriorRespeitaMascaraEExcluiIpDoComputador()
    {
        var local = IPAddress.Parse("192.168.18.105");
        var ips = LocalizadorPS3.Vizinhos(local, 29, IPAddress.Parse(Antigo)).ToArray();
        Assert.Equal(["192.168.18.107", "192.168.18.108", "192.168.18.109", "192.168.18.110"],
            ips.Select(ip => ip.ToString()));

        var redeMaior = LocalizadorPS3.Vizinhos(local, 16, IPAddress.Parse("192.168.0.106")).ToArray();
        Assert.Equal(253, redeMaior.Length);
        Assert.Equal("192.168.18.106", redeMaior[0].ToString());
        Assert.All(redeMaior, ip => Assert.StartsWith("192.168.18.", ip.ToString()));
    }

    [Theory]
    [InlineData("192.168.18.105", 24, true)]
    [InlineData("192.168.18.105", 29, true)]
    [InlineData("192.168.18.114", 29, false)]
    [InlineData("192.168.19.201", 23, true)]
    [InlineData("192.168.19.201", 24, false)]
    [InlineData("::1", 24, false)]
    public void ComparaPrefixosMesmoComBitsDeHost(string local, int prefixo, bool esperado) =>
        Assert.Equal(esperado, LocalizadorPS3.MesmaRede(IPAddress.Parse(local), prefixo, IPAddress.Parse(Antigo)));

    private async Task<ResumoBackup> ExecutarAsync(Func<Uri, HttpResponseMessage> responder)
    {
        var config = Configuracao.Carregar(Arquivo);
        using var http = new HttpClient(new Simulador(url =>
        {
            _pedidos.Add(url);
            return responder(url);
        }));
        var cliente = new ClienteWebMan(http, TimeSpan.FromSeconds(config.TimeoutSegundos), intervaloListagemMs: 0);
        var resumo = new ResumoBackup();
        IPAddress[] candidatos = [IPAddress.Parse("192.168.18.107"), IPAddress.Parse(Novo), IPAddress.Parse("192.168.18.109")];
        await new ServicoBackup(config, cliente, resumo, candidatos).ExecutarAsync(CancellationToken.None);
        return resumo;
    }

    private static HttpResponseMessage RespostaPS3(Uri url, bool comBase = true)
    {
        string head = comBase ? $"<base href='{url.AbsolutePath}'>" : "<title>webMAN MOD</title>";
        return url.AbsolutePath switch
        {
            Save => Texto($"<head>{head}</head><table id='files'><tr><td><a class='w' href='a.bin'>a</a></td></tr></table>"),
            Save + "a.bin" => Texto("save"),
            Trophy => Texto($"<head>{head}</head><table id='files'></table>"),
            "/dev_hdd0/tmp/" or "/dev_hdd0/xmlhost/" or "/dev_flash/vsh/resource/explore/xmb/" =>
                Texto("<table id='files'></table>"),
            WebMan => Texto("wm"),
            _ => throw new InvalidOperationException($"Rota inesperada {url}")
        };
    }

    private static HttpResponseMessage Texto(string valor) => new() { Content = new StringContent(valor) };

    private sealed class Simulador(Func<Uri, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage pedido, CancellationToken token) =>
            Task.FromResult(responder(pedido.RequestUri!));
    }

    public void Dispose() => _pasta.Delete(recursive: true);
}
