using Xunit;

namespace PS3Backup.Tests;

public sealed class IncrementalTests : IDisposable
{
    private const string Save = "/dev_hdd0/home/00000006/savedata/";
    private const string Trophy = "/dev_hdd0/home/00000006/trophy/";
    private const string Tmp = "/dev_hdd0/tmp/";
    private const string Config = Tmp + "wm_config.bin";
    private readonly DirectoryInfo _pasta = Directory.CreateTempSubdirectory("PS3BackupIncremental-");
    private readonly List<string> _downloads = [];
    private string Indice => Path.Combine(_pasta.FullName, ".ps3backup.json");
    private string Local(string nome) => Path.Combine(_pasta.FullName, "Save", nome);

    [Fact]
    public void LeBytesExatosEDataDaLinhaSemUsarOTamanhoArredondado()
    {
        var raiz = new Uri("http://ps3" + Save);
        const string html = """
            <table id="files">
              <tr><td><a class="w pic" href="ICON0.PNG">...</a></td>
                  <td><a href="/copy.ps3/ICON0.PNG" title="14,214 b copy to /dev_usb000">13 KB</a> &nbsp;</td>
                  <td>30-Aug-2026 22:30</td></tr>
              <tr><td><a class="w" href="GT6.0">GT6.0</a></td><td> 320 b &nbsp;</td><td>30-Aug-2026 22:30</td></tr>
              <tr><td><a class="w" href="EXTRA">...</a></td><td>13 KB</td><td>?</td></tr>
            </table>
            """;
        var itens = WebManParser.Listar(html, raiz, raiz).ToArray();
        Assert.Equal(3, itens.Length);
        Assert.Equal(14214L, itens[0].Tamanho);
        Assert.Equal(new DateTime(2026, 8, 30, 22, 30, 0), itens[0].Modificado);
        Assert.Equal(320L, itens[1].Tamanho);
        Assert.Null(itens[2].Tamanho);
        Assert.Null(itens[2].Modificado);
    }

    [Fact]
    public async Task MigraSomenteCopiaConferidaMaisAntigaSemPerderMudancasNaMesmaHora()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Local("a"))!);
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData("aaaa"u8));
        var anterior = new Dictionary<string, object>();
        foreach (string nome in new[] { "a", "b", "c" })
        {
            File.WriteAllText(Local(nome), nome == "c" ? "xxxx" : "aaaa");
            anterior[Save + nome] = new { Tamanho = 4, CopiadoEmUtc = "2026-08-30T22:32:15Z", Sha256 = hash };
        }
        File.WriteAllText(Indice, System.Text.Json.JsonSerializer.Serialize(anterior));
        var linhas = Linha("a") + Linha("b", "22:32") + Linha("c");
        var resumo = await ExecutarAsync(linhas, _ => "aaaa");
        Assert.Equal([Save + "b", Save + "c", Config], _downloads);
        Assert.Equal(1, resumo.Inalterados);
        await ExecutarAsync(linhas, _ => "aaaa");
        Assert.Empty(_downloads);
    }

    [Fact]
    public async Task ReleArquivoCopiadoNoMinutoDaAlteracaoMesmoComDataETamanhoIguais()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Local("a"))!);
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData("aaaa"u8));
        var indice = new Dictionary<string, object>();
        foreach (var nome in new[] { "a", "b" })
        {
            File.WriteAllText(Local(nome), "aaaa");
            indice[Save + nome] = new
            {
                Tamanho = 4, Modificado = "2026-08-30T22:30:00", Sha256 = hash,
                CopiadoEmUtc = nome == "a" ? "2026-08-30T22:30:59Z" : "2026-08-30T22:31:00Z"
            };
        }
        File.WriteAllText(Indice, System.Text.Json.JsonSerializer.Serialize(indice));
        var linhas = Linha("a") + Linha("b");
        await ExecutarAsync(linhas, _ => "bbbb");

        Assert.Equal([Save + "a", Config], _downloads);
        Assert.Equal("bbbb", File.ReadAllText(Local("a")));
        Assert.Equal("aaaa", File.ReadAllText(Local("b")));
        await ExecutarAsync(linhas, _ => "bbbb");
        Assert.Empty(_downloads);
    }

    [Fact]
    public async Task SegundaExecucaoReutilizaIndiceSemBaixarInalteradosOuOutrosArquivosDeTmp()
    {
        var inicial = await ExecutarAsync(Linha("a.bin"), _ => "aaaa");
        Assert.Equal([Save + "a.bin", Config], _downloads);
        Assert.Equal((2, 0, 0), (inicial.Arquivos, inicial.Inalterados, inicial.Falhas));
        var anterior = File.ReadAllBytes(Indice);

        var seguinte = await ExecutarAsync(Linha("a.bin"), _ => "aaaa");
        Assert.Empty(_downloads);
        Assert.Equal((0, 2, 0, 0L), (seguinte.Arquivos, seguinte.Inalterados, seguinte.Falhas, seguinte.Bytes));
        Assert.Equal(anterior, File.ReadAllBytes(Indice));
    }

    [Fact]
    public async Task BaixaSomenteNovosAlteradosAusentesOuComHashLocalDivergente()
    {
        var original = Linha("data") + Linha("local") + Linha("ausente") + Linha("tamanho") + Linha("igual");
        await ExecutarAsync(original, _ => "aaaa");
        File.WriteAllText(Local("local"), "xxxx");
        File.Delete(Local("ausente"));

        var alterado = Linha("data", "22:31") + Linha("local") + Linha("ausente")
                       + Linha("tamanho", bytes: 5) + Linha("igual") + Linha("novo");
        var resumo = await ExecutarAsync(alterado, nome => nome switch
        {
            "data" => "bbbb",
            "tamanho" => "maior",
            _ => "aaaa"
        });

        Assert.Equal([Save + "data", Save + "local", Save + "ausente", Save + "tamanho", Save + "novo"], _downloads);
        Assert.Equal((5, 2, 0, 21L), (resumo.Arquivos, resumo.Inalterados, resumo.Falhas, resumo.Bytes));
        Assert.Equal("bbbb", File.ReadAllText(Local("data")));
        Assert.Equal("aaaa", File.ReadAllText(Local("local")));
        Assert.Equal("aaaa", File.ReadAllText(Local("ausente")));
    }

    [Fact]
    public async Task ConflitoDeNomesNoWindowsPreservaTodosOsCandidatos()
    {
        await ExecutarAsync(Linha("a.bin"), _ => "bom!");
        var antes = File.ReadAllBytes(Indice);
        var resultado = await ExecutarAsync(Linha("a.bin", "23:00") + Linha("A.bin", "23:00"), _ => "novo");

        Assert.Equal(1, resultado.Falhas);
        Assert.Empty(_downloads);
        Assert.Equal("bom!", File.ReadAllText(Local("a.bin")));
        Assert.Equal(antes, File.ReadAllBytes(Indice));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RecusaComponenteLocalQueMudouAposVerificacaoDoIndice(bool apagado)
    {
        await ExecutarAsync(Jogo, _ => "bom!", Linha("dados") + Linha("icone"));
        var antes = File.ReadAllBytes(Indice);
        var versao = Assert.Single(Versoes);
        var icone = Path.Combine(versao, "icone");
        var resultado = await ExecutarAsync(Jogo, _ =>
        {
            if (apagado)
                File.Delete(icone);
            else
                File.WriteAllText(icone, "xxxx");
            return "novo";
        }, Linha("dados", "23:00") + Linha("icone"));

        Assert.Equal(1, resultado.Falhas);
        Assert.Equal(0, resultado.VersoesSalvas);
        Assert.Equal(versao, Assert.Single(Versoes));
        Assert.Equal("bom!", LerJogo("dados"));
        Assert.Equal(antes, File.ReadAllBytes(Indice));
        Assert.Empty(_pasta.GetDirectories("*.tmp", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NaoSobrescreveIndiceCriadoOuAlteradoDuranteDownload(bool jaExistia)
    {
        if (jaExistia)
            await ExecutarAsync(Linha("dados"), _ => "bom!");

        const string externo = "{ }";
        var resultado = await ExecutarAsync(Linha("dados", "23:00"), _ =>
        {
            File.WriteAllText(Indice, externo);
            return "novo";
        });

        Assert.Equal(externo, File.ReadAllText(Indice));
        Assert.Equal(1, resultado.Falhas);
        Assert.Equal(EstadoMonitoramento.Indisponivel, resultado.Monitoramento);
        Assert.Empty(_pasta.GetFiles("*.tmp"));
    }

    [Fact]
    public async Task IndiceDuplicadoNaoPermitePularArquivoAlterado()
    {
        await ExecutarAsync(Linha("dados"), _ => "bom!");
        var json = File.ReadAllText(Indice);
        File.WriteAllText(Indice, json[..^1] + "," + json[1..]);

        var resultado = await ExecutarAsync(Linha("dados"), _ => "novo");
        Assert.Equal(0, resultado.Falhas);
        Assert.Equal("novo", File.ReadAllText(Local("dados")));
        Assert.Contains(Save + "dados", _downloads);
        await ExecutarAsync(Linha("dados"), _ => "novo");
        Assert.Empty(_downloads);
    }

    [Fact]
    public async Task IndiceLegadoComDataMinimaForcaNovaLeituraSemInterromperCiclo()
    {
        var itens = new Dictionary<string, object>
        {
            [Save + "a"] = new { Tamanho = 4, CopiadoEmUtc = DateTime.MinValue, Sha256 = "invalido" }
        };
        File.WriteAllText(Indice, System.Text.Json.JsonSerializer.Serialize(itens));
        var resultado = await ExecutarAsync(Linha("a"), _ => "bom!");
        Assert.Equal(0, resultado.Falhas);
        Assert.Equal("bom!", File.ReadAllText(Local("a")));
    }

    [Fact]
    public async Task DownloadMenorQueAListagemPreservaIndiceECopiaParaProximaTentativa()
    {
        await ExecutarAsync(Linha("jogo"), _ => "aaaa");
        var anterior = File.ReadAllBytes(Indice);
        var novaData = Linha("jogo", "22:31");
        var falha = await ExecutarAsync(novaData, _ => "bb");

        Assert.Equal(1, falha.Falhas);
        Assert.Equal("aaaa", File.ReadAllText(Local("jogo")));
        Assert.Equal(anterior, File.ReadAllBytes(Indice));
        Assert.Empty(_pasta.GetFiles("*.tmp", SearchOption.AllDirectories));

        var seguinte = await ExecutarAsync(novaData, _ => "bbbb");
        Assert.Equal([Save + "jogo"], _downloads);
        Assert.Equal((1, 1, 0), (seguinte.Arquivos, seguinte.Inalterados, seguinte.Falhas));
        Assert.Equal("bbbb", File.ReadAllText(Local("jogo")));
        Assert.NotEqual(anterior, File.ReadAllBytes(Indice));
    }

    [Fact]
    public async Task EncontraMudancaInternaMesmoComDataDaPastaIgual()
    {
        const string pasta = """
            <tr><td><a class="d" href="Jogo/">Jogo</a></td><td>&lt;dir&gt;</td><td>30-Aug-2026 22:30</td></tr>
            """;
        await ExecutarAsync(pasta, _ => "aaaa", Linha("dados"));
        var igual = await ExecutarAsync(pasta, _ => "aaaa", Linha("dados"));
        Assert.Equal(3, igual.Inalterados);
        Assert.Empty(_downloads);
        var alterado = await ExecutarAsync(pasta, _ => "bbbb", Linha("dados", "22:31"));
        Assert.Equal([Save + "Jogo/dados"], _downloads);
        Assert.Equal(1, alterado.Arquivos);
        Assert.Equal("bbbb", LerJogo("dados"));
    }

    private const string Jogo = """<tr><td><a class="d" href="Jogo/">Jogo</a></td></tr>""";
    private string Historico => Local("ABC/Jogo");
    private string[] Versoes => System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(Historico,
        ".versoes.json")))!["Pastas"]!.AsArray().Select(n => Path.Combine(Historico, n!.GetValue<string>())).ToArray();

    [Fact]
    public async Task CriaGuiaParaJogoNovoERecriaSemBaixarNovamente()
    {
        var guia = Path.Combine(Historico, GuiasRestauracao.Nome);
        await ExecutarAsync("", _ => "aaaa");
        Assert.False(Directory.Exists(Historico));

        var novo = await ExecutarAsync(Jogo, _ => "aaaa", Linha("dados"));
        Assert.Equal(0, novo.Falhas);
        Assert.Contains(Save + "Jogo/", File.ReadAllText(guia));
        var versao = Assert.Single(Versoes);
        Assert.False(File.Exists(Path.Combine(versao, "COMO RESTAURAR.txt")));

        File.Delete(guia);
        var seguinte = await ExecutarAsync(Jogo, _ => "aaaa", Linha("dados"));
        Assert.Equal(0, seguinte.Falhas);
        Assert.Empty(_downloads);
        Assert.Equal(versao, Assert.Single(Versoes));
        Assert.Contains(Save + "Jogo/", File.ReadAllText(guia));
    }

    [Fact]
    public async Task PreservaUmaVersaoCompletaPorMudancaDeConteudo()
    {
        await ExecutarAsync(Jogo, _ => "bom!", Linha("dados") + Linha("icone"));
        var mudanca = Linha("dados", "22:31") + Linha("icone");
        await ExecutarAsync(Jogo, _ => "novo", mudanca);

        Assert.Equal([Save + "Jogo/dados"], _downloads);
        Assert.Equal(2, Versoes.Length);
        var versao = Versoes[0];
        Assert.Equal("bom!", File.ReadAllText(Path.Combine(versao, "dados")));
        Assert.Equal("bom!", File.ReadAllText(Path.Combine(versao, "icone")));
        Assert.Equal("novo", LerJogo("dados"));
        Assert.Equal("bom!", LerJogo("icone"));

        await ExecutarAsync(Jogo, _ => "novo", Linha("dados", "22:32") + Linha("icone"));
        Assert.Equal(2, Directory.GetDirectories(Historico).Length);
        await ExecutarAsync(Jogo, _ => "novo", Linha("dados", "22:32") + Linha("icone"));
        Assert.Empty(_downloads);
        Assert.Equal(2, Directory.GetDirectories(Historico).Length);
    }

    [Theory]
    [InlineData("x", 4)]
    [InlineData("", 0)]
    public async Task FalhaNoSegundoArquivoPreservaTodoOSaveEOIndice(string corpo, int tamanho)
    {
        await ExecutarAsync(Jogo, _ => "bom!", Linha("dados") + Linha("param"));
        var anterior = File.ReadAllBytes(Indice);
        var resultado = await ExecutarAsync(Jogo, nome => nome == "Jogo/dados" ? "novo" : corpo,
            Linha("dados", "22:31") + Linha("param", "22:31", tamanho));
        Assert.Equal(1, resultado.Falhas);
        using var destaques = new StringWriter();
        resultado.ExibirDestaques(destaques);
        Assert.Contains("param", destaques.ToString());
        Assert.Equal("bom!", LerJogo("dados"));
        Assert.Equal("bom!", LerJogo("param"));
        Assert.Equal(anterior, File.ReadAllBytes(Indice));
        Assert.Single(Directory.GetDirectories(Historico));
        Assert.Empty(_pasta.GetDirectories("*.tmp", SearchOption.AllDirectories));
    }

    private string LerJogo(string nome) => File.ReadAllText(Path.Combine(Versoes[^1], nome));

    [Fact]
    public async Task QuartaVersaoSoRemoveAMaisAntigaDepoisDaConfirmacao()
    {
        foreach (var hora in new[] { "15:00", "15:05", "15:10" })
        {
            var resumo = await ExecutarAsync(Jogo, _ => hora, Linha("dados", hora, 5));
            Assert.Equal(1, resumo.VersoesSalvas);
        }
        var antes = Versoes;
        Assert.Equal(3, antes.Length);
        var avulsa = Directory.CreateDirectory(Path.Combine(Historico, "minha-copia"));
        var falha = await ExecutarAsync(Jogo, _ => "x", Linha("dados", "15:15", 5));
        Assert.Equal(1, falha.Falhas);
        Assert.Equal(antes, Versoes);
        Assert.All(antes, p => Assert.True(Directory.Exists(p)));

        var quarta = await ExecutarAsync(Jogo, _ => "15:15", Linha("dados", "15:15", 5));
        Assert.Equal(1, quarta.VersoesSalvas);
        Assert.Equal(["15:05", "15:10", "15:15"], Versoes.Select(p => File.ReadAllText(Path.Combine(p, "dados"))));
        Assert.False(Directory.Exists(antes[0]));
        Assert.True(Directory.Exists(avulsa.FullName));
        Assert.True(File.Exists(Path.Combine(Historico, GuiasRestauracao.Nome)));
        Assert.All(Versoes, p => Assert.False(File.Exists(Path.Combine(p, "COMO RESTAURAR.txt"))));
    }

    [Fact]
    public async Task ReorganizaHistoricoExistenteSemNovoDownloadOuAlteracaoDoIndice()
    {
        await ExecutarAsync(Jogo, _ => "bom!", Linha("dados"));
        var indice = File.ReadAllBytes(Indice);
        var versao = Assert.Single(Versoes);
        Directory.Move(Historico, Local("Jogo"));

        var resultado = await ExecutarAsync(Jogo, _ => throw new InvalidOperationException(), Linha("dados"));

        Assert.Empty(_downloads);
        Assert.Equal(0, resultado.Falhas);
        Assert.Equal(0, resultado.VersoesSalvas);
        Assert.Equal(indice, File.ReadAllBytes(Indice));
        Assert.Equal(versao, Assert.Single(Versoes));
        Assert.Equal("bom!", LerJogo("dados"));
        Assert.False(Directory.Exists(Local("Jogo")));
    }

    [Fact]
    public async Task OrganizaBackupLegadoSemRebaixarOsArquivos()
    {
        await ExecutarAsync(Jogo, _ => "bom!", Linha("dados"));
        var original = Assert.Single(Versoes);
        Directory.CreateDirectory(Local("Jogo"));
        File.Move(Path.Combine(original, "dados"), Local("Jogo/dados"));
        File.Move(Path.Combine(original, "PARAM.SFO"), Local("Jogo/PARAM.SFO"));
        Directory.Delete(original);
        File.Delete(Path.Combine(Historico, ".versoes.json"));
        File.Move(Path.Combine(Historico, GuiasRestauracao.Nome), Local("Jogo/COMO RESTAURAR.txt"));
        Directory.Delete(Historico);
        var migrado = await ExecutarAsync(Jogo, _ => throw new InvalidOperationException(), Linha("dados"));
        Assert.Equal(0, migrado.Falhas);
        Assert.Empty(_downloads);
        Assert.Single(Versoes);
        Assert.Equal("bom!", LerJogo("dados"));
        Assert.True(File.Exists(Path.Combine(Historico, GuiasRestauracao.Nome)));
        Assert.False(File.Exists(Path.Combine(Versoes[0], "COMO RESTAURAR.txt")));

        await ExecutarAsync(Jogo, _ => "novo", Linha("dados", "22:31"));
        Assert.Equal(["bom!", "novo"], Versoes.Select(p => File.ReadAllText(Path.Combine(p, "dados"))));
    }

    [Fact]
    public async Task AtualizaSaveLegadoComGuiaSemCopiarOTxtNemAlterarADataOriginal()
    {
        Directory.CreateDirectory(Local("Jogo"));
        var dados = Local("Jogo/dados");
        File.WriteAllText(dados, "bom!");
        File.SetLastWriteTime(dados, new DateTime(2025, 1, 16, 15, 5, 0));
        GuiasRestauracao.Gravar(Local("Jogo"),
            GuiasRestauracao.Save(new Uri("http://ps3" + Save + "Jogo/"), "00000006"));

        var resumo = await ExecutarAsync(Jogo, _ => "novo", Linha("dados"));

        Assert.Equal(0, resumo.Falhas);
        Assert.Equal(2, Versoes.Length);
        Assert.Equal("16_01_2025 - 15_05_00", Path.GetFileName(Versoes[0]));
        Assert.Equal("bom!", File.ReadAllText(Path.Combine(Versoes[0], "dados")));
        Assert.Equal("novo", LerJogo("dados"));
        Assert.True(File.Exists(Path.Combine(Historico, GuiasRestauracao.Nome)));
        Assert.All(Versoes, p => Assert.False(File.Exists(Path.Combine(p, "COMO RESTAURAR.txt"))));
    }

    [Fact]
    public async Task NaoMisturaVersoesQuandoUmComponenteDesaparece()
    {
        await ExecutarAsync(Jogo, _ => "bom!", Linha("dados") + Linha("PARAM.PFD", bytes: 32768));
        var anterior = File.ReadAllBytes(Indice);
        var resultado = await ExecutarAsync(Jogo, _ => "novo", Linha("dados", "22:31"));
        Assert.Equal(1, resultado.Falhas);
        Assert.Equal(0, resultado.VersoesSalvas);
        Assert.Single(Versoes);
        Assert.Equal("bom!", LerJogo("dados"));
        Assert.Equal(SaveSimulado.Pfd(), File.ReadAllBytes(Path.Combine(Versoes[0], "PARAM.PFD")));
        Assert.Equal(anterior, File.ReadAllBytes(Indice));
    }

    [Fact]
    public async Task NaoPublicaEnquantoOJogoAindaEstaGravando()
    {
        await ExecutarAsync(Jogo, _ => "bom!", Linha("dados"));
        var anterior = File.ReadAllBytes(Indice);
        var resultado = await ExecutarAsync(Jogo, _ => "novo", Linha("dados", "22:31"), Linha("dados", "22:32"));
        Assert.Equal(1, resultado.Falhas);
        Assert.Equal(0, resultado.VersoesSalvas);
        Assert.Single(Versoes);
        Assert.Equal("bom!", LerJogo("dados"));
        Assert.Equal(anterior, File.ReadAllBytes(Indice));
    }

    private static string Linha(string nome, string hora = "22:30", int bytes = 4) =>
        $"""<tr><td><a class="w" href="{nome}">...</a></td><td>{bytes} b</td><td>30-Aug-2026 {hora}</td></tr>""";

    private async Task<ResumoBackup> ExecutarAsync(string linhas, Func<string, string> conteudo,
        string? conteudoPasta = null, string? segundaListagem = null)
    {
        _downloads.Clear();
        var sfo = Linha("PARAM.SFO", bytes: SaveSimulado.Sfo().Length);
        using var http = new HttpClient(new Simulador(rota =>
        {
            if (!rota.EndsWith('/'))
                _downloads.Add(rota);
            return rota switch
            {
                Save => $"<table id='files'>{linhas}</table>",
                Save + "Jogo/" => $"<table id='files'>{sfo}{(_downloads.Count > 0 ? segundaListagem ?? conteudoPasta : conteudoPasta)}</table>",
                Save + "Jogo/PARAM.SFO" => System.Text.Encoding.UTF8.GetString(SaveSimulado.Sfo()),
                Save + "Jogo/PARAM.PFD" => System.Text.Encoding.UTF8.GetString(SaveSimulado.Pfd()),
                Trophy => "<table id='files'></table>",
                Tmp => $"<table id='files'>{Linha("wm_config.bin")}{Linha("outro.bin")}</table>",
                Config => "conf",
                _ when rota.StartsWith(Save, StringComparison.Ordinal) => conteudo(rota[Save.Length..]),
                _ => throw new InvalidOperationException($"Rota inesperada: {rota}")
            };
        }));
        var config = new Configuracao
        {
            EnderecoPS3 = new Uri("http://ps3"),
            PastaRaiz = _pasta.FullName,
            Perfis = ["00000006"],
            TimeoutSegundos = 10,
            IncluirXmbEXmlhost = false,
            ArquivosWebMan = [Config]
        };
        var resumo = new ResumoBackup();
        var cliente = new ClienteWebMan(http, TimeSpan.FromSeconds(config.TimeoutSegundos), intervaloListagemMs: 0);
        await new ServicoBackup(config, cliente, resumo, []).ExecutarAsync(CancellationToken.None);
        return resumo;
    }

    private sealed class Simulador(Func<string, string> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage pedido, CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage { Content = new StringContent(responder(pedido.RequestUri!.AbsolutePath)) });
    }

    public void Dispose() => _pasta.Delete(recursive: true);
}
