using Xunit;

namespace PS3Backup.Tests;

public sealed class ValidacaoSaveTests : IDisposable
{
    private const string Raiz = "/dev_hdd0/home/00000006/savedata/";
    private const string Jogo = Raiz + "JOGO/";
    private readonly DirectoryInfo _raiz = Directory.CreateTempSubdirectory("PS3BackupValidacao-");
    private readonly List<string> _pedidos = [];
    private readonly Dictionary<string, byte[]> _dados = new()
    {
        ["PARAM.SFO"] = SaveSimulado.Sfo(),
        ["dados"] = Enumerable.Repeat((byte)1, 4096).ToArray()
    };
    private string Pasta => Path.Combine(_raiz.FullName, "Save", "ABC", "JOGO");
    private string Indice => Path.Combine(_raiz.FullName, ".ps3backup.json");
    private HistoricoSave Historico => new(Pasta, "00000006");
    private HistoricoSave Quarentena => Historico.AbrirQuarentena(2);
    private Configuracao Config => new()
    {
        EnderecoPS3 = new Uri("http://ps3"),
        PastaRaiz = _raiz.FullName,
        Perfis = ["00000006"],
        TimeoutSegundos = 10,
        LimiteQuarentena = 2,
        ArquivosWebMan = ["/dev_hdd0/tmp/wm_config.bin"]
    };

    [Theory]
    [InlineData(127, 0, false)]
    [InlineData(128, 0, true)]
    [InlineData(65535, 1, false)]
    [InlineData(65536, 65, true)]
    [InlineData(65536, 66, false)]
    [InlineData(100000, 100, true)]
    [InlineData(100000, 101, false)]
    public async Task MantemLimiaresDeZerosSemVersaoAnterior(int tamanho, int naoZerados, bool suspeito)
    {
        var dados = new byte[tamanho];
        dados.AsSpan(tamanho - naoZerados).Fill(1);
        _dados["dados"] = dados;
        var resumo = await ExecutarAsync(1);
        Assert.Equal(0, resumo.Falhas);
        Assert.Equal(suspeito ? 1 : 0, resumo.NovasQuarentenas);
        Assert.Equal(suspeito ? 0 : 1, resumo.VersoesSalvas);
    }

    [Fact]
    public async Task DetectaTrechoZeradoAtravessandoDoisBlocos()
    {
        _dados["dados"] = Enumerable.Repeat((byte)1, 131072).ToArray();
        Assert.Equal(1, (await ExecutarAsync(1)).VersoesSalvas);
        Array.Clear(_dados["dados"], 32768, 65536);
        Assert.Equal(1, (await ExecutarAsync(2)).NovasQuarentenas);
        Assert.Contains("zerados", File.ReadAllText(Path.Combine(Quarentena.Atual, "DIAGNOSTICO.txt")));
        Assert.Single(Historico.Versoes);
    }

    [Fact]
    public async Task TambemConfereDepoisDeReceberBytesIdenticosComNovaData()
    {
        await ExecutarAsync(1);
        var indice = File.ReadAllBytes(Indice);
        var resumo = await ExecutarAsync(2, mudarNaConsulta: 3);
        Assert.Equal(1, resumo.Rejeitadas);
        Assert.Equal(indice, File.ReadAllBytes(Indice));
        Assert.Single(Historico.Versoes);
        Assert.Equal([Raiz, Jogo, Jogo, Jogo + "dados", Jogo, Raiz], _pedidos);
    }

    [Fact]
    public async Task EstabilidadeAntesEDepoisSoParaMudancas()
    {
        Assert.Equal(1, (await ExecutarAsync(1)).VersoesSalvas);
        Assert.Equal([Raiz, Jogo, Jogo, Jogo + "PARAM.SFO", Jogo + "dados", Jogo, Raiz, Jogo], _pedidos);
        var antes = File.ReadAllBytes(Indice);
        Assert.Equal(2, (await ExecutarAsync(1)).Inalterados);
        Assert.Equal([Raiz, Jogo, Raiz, Jogo], _pedidos);

        _dados["dados"][0] = 2;
        Assert.Equal(1, (await ExecutarAsync(2, mudarNaConsulta: 2)).Rejeitadas);
        Assert.Equal([Raiz, Jogo, Jogo, Raiz], _pedidos);
        var apos = await ExecutarAsync(2, mudarNaConsulta: 3);
        Assert.Equal(1, apos.Rejeitadas);
        using var destaques = new StringWriter();
        apos.ExibirDestaques(destaques);
        Assert.Contains("após o download", destaques.ToString());
        Assert.Equal([Raiz, Jogo, Jogo, Jogo + "dados", Jogo, Raiz], _pedidos);
        Assert.Equal(antes, File.ReadAllBytes(Indice));
        Assert.Single(Historico.Versoes);
        Assert.False(Quarentena.TemCopia);
        Assert.Empty(_raiz.GetDirectories("*.tmp", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    [InlineData(8)]
    [InlineData(12)]
    [InlineData(16)]
    [InlineData(20)]
    [InlineData(22)]
    [InlineData(24)]
    [InlineData(28)]
    [InlineData(32)]
    [InlineData(36)]
    public void RecusaSfoComCabecalhoOuTabelaInvalidos(int posicao)
    {
        Directory.CreateDirectory(Pasta);
        var sfo = SaveSimulado.Sfo();
        sfo[posicao] = posicao == 36 ? (byte)0 : (byte)255;
        File.WriteAllBytes(Path.Combine(Pasta, "PARAM.SFO"), sfo);
        Assert.Throws<InvalidDataException>(() => ValidadorSave.Verificar(Pasta, [], default));
    }

    [Fact]
    public async Task ComponenteZeradoNaListagemNaoProvocaTransferencia()
    {
        await ExecutarAsync(1);
        var anterior = Historico.Atual;
        _dados["dados"] = [];
        var rejeitada = await ExecutarAsync(2);
        Assert.Equal(1, rejeitada.Rejeitadas);
        Assert.Equal([Raiz, Jogo, Raiz], _pedidos);
        Assert.Equal(anterior, Historico.Atual);
        Assert.False(Quarentena.TemCopia);
    }

    [Fact]
    public async Task PfdComApenasCabecalhoVaiParaQuarentena()
    {
        var pfd = SaveSimulado.Pfd();
        pfd[32] = 0;
        _dados["PARAM.PFD"] = pfd;
        Assert.Equal(1, (await ExecutarAsync(1)).NovasQuarentenas);
        Assert.False(Historico.TemCopia);
    }

    [Fact]
    public async Task RejeitaAusenciaOuCorrupcaoDoSfoSemPublicar()
    {
        _dados.Remove("PARAM.SFO");
        Assert.Equal(1, (await ExecutarAsync(1)).Rejeitadas);
        Assert.Equal([Raiz, Jogo, Raiz], _pedidos);
        _dados["PARAM.SFO"] = [0, 1, 2];
        Assert.Equal(1, (await ExecutarAsync(2)).Rejeitadas);
        Assert.Equal([Raiz, Jogo, Raiz], _pedidos);
        _dados["PARAM.SFO"] = new byte[128];
        Assert.Equal(1, (await ExecutarAsync(3)).Rejeitadas);
        Assert.Contains(Jogo + "PARAM.SFO", _pedidos);
        Assert.False(Historico.TemCopia);
        Assert.False(Quarentena.TemCopia);
        Assert.False(File.Exists(Indice));
    }

    [Fact]
    public async Task IsolaPfdEIconeSemHistoricoDepoisAceitaVersaoSaudavel()
    {
        _dados["PARAM.PFD"] = new byte[32768];
        _dados["ICON0.PNG"] = "abc"u8.ToArray();
        var isolada = await ExecutarAsync(1);
        Assert.Equal((1, 0, 0), (isolada.NovasQuarentenas, isolada.VersoesSalvas, isolada.Falhas));
        using var destaques = new StringWriter();
        isolada.ExibirDestaques(destaques);
        var texto = destaques.ToString();
        Assert.Contains("NOVA QUARENTENA", texto);
        Assert.Contains(Path.Combine("ABC", "JOGO"), texto);
        Assert.Contains("PARAM.PFD", texto);
        Assert.Contains("ICON0.PNG", texto);
        var caminho = Assert.Single(Quarentena.Versoes);
        var relatorio = File.ReadAllText(Path.Combine(caminho, "DIAGNOSTICO.txt"));
        Assert.Contains("PARAM.PFD", relatorio);
        Assert.Contains("ICON0.PNG", relatorio);
        Assert.True(File.Exists(Path.Combine(Pasta, GuiasRestauracao.Nome)));
        Assert.False(Historico.TemCopia);
        Assert.False(File.Exists(Indice));
        var repetida = await ExecutarAsync(1);
        Assert.Equal((1, 0, 0), (repetida.EmQuarentena, repetida.NovasQuarentenas, repetida.Arquivos));
        using var seguintes = new StringWriter();
        repetida.ExibirDestaques(seguintes);
        Assert.Contains("JÁ EM QUARENTENA", seguintes.ToString());
        Assert.DoesNotContain("NOVA QUARENTENA", seguintes.ToString());
        Assert.Equal([Raiz, Jogo, Raiz, Jogo], _pedidos);

        _dados["PARAM.PFD"] = SaveSimulado.Pfd();
        _dados.Remove("ICON0.PNG");
        Assert.Equal(1, (await ExecutarAsync(2)).VersoesSalvas);
        Assert.Single(Historico.Versoes);
        Assert.Equal(caminho, Assert.Single(Quarentena.Versoes));
        Assert.False(Directory.Exists(Path.Combine(Historico.Atual, "Quarentena")));
        Assert.False(File.Exists(Path.Combine(Historico.Atual, GuiasRestauracao.Nome)));
    }

    [Fact]
    public async Task LimiteIndependenteComDiagnosticoSemRotacionarVersoesBoas()
    {
        for (int i = 1; i <= 3; i++)
        {
            _dados["dados"][0] = (byte)i;
            Assert.Equal(1, (await ExecutarAsync(i)).VersoesSalvas);
        }
        var antes = File.ReadAllBytes(Indice);
        var salvas = Historico.Versoes.ToArray();
        _dados["dados"] = new byte[4096];
        Assert.Equal(1, (await ExecutarAsync(4)).NovasQuarentenas);
        var primeira = Quarentena.Atual;
        Assert.Contains("zerados", File.ReadAllText(Path.Combine(primeira, "DIAGNOSTICO.txt")));
        _dados["dados"] = [12, 13];
        Assert.Equal(1, (await ExecutarAsync(5)).NovasQuarentenas);
        var segunda = Quarentena.Atual;
        Assert.Contains("diminuiu", File.ReadAllText(Path.Combine(segunda, "DIAGNOSTICO.txt")));
        Assert.Equal(SaveSimulado.Sfo(), File.ReadAllBytes(Path.Combine(segunda, "Dados", "PARAM.SFO")));
        _dados["dados"] = [13, 14];
        Assert.Equal(1, (await ExecutarAsync(6)).NovasQuarentenas);
        Assert.False(Directory.Exists(primeira));
        Assert.Equal(2, Quarentena.Versoes.Count());
        Assert.Contains(segunda, Quarentena.Versoes);
        Assert.Equal(antes, File.ReadAllBytes(Indice));
        Assert.Equal(salvas, Historico.Versoes);
        Assert.All(salvas, versao => Assert.True(Directory.Exists(versao)));
        _dados["dados"] = Enumerable.Repeat((byte)7, 4096).ToArray();
        Assert.Equal(1, (await ExecutarAsync(7)).VersoesSalvas);
        Assert.Equal(3, Historico.Versoes.Count());
        Assert.False(Directory.Exists(salvas[0]));
    }

    [Fact]
    public async Task SemDataConfiavelConfereBytesMasNaoDuplicaQuarentena()
    {
        _dados["dados"] = new byte[4096];
        Assert.Equal(1, (await ExecutarAsync(1, semData: true)).NovasQuarentenas);
        var anterior = Quarentena.Atual;
        var repetida = await ExecutarAsync(1, semData: true);
        Assert.Equal(0, repetida.NovasQuarentenas);
        Assert.Equal(1, repetida.EmQuarentena);
        Assert.Equal(anterior, Assert.Single(Quarentena.Versoes));
    }

    [Fact]
    public async Task MesmosBytesSuspeitosComOutraDataNaoDuplicamNemCausamDownloadsContinuos()
    {
        _dados["dados"] = new byte[4096];
        await ExecutarAsync(1);
        var anterior = Quarentena.Atual;
        var conferida = await ExecutarAsync(2);
        Assert.Equal(0, conferida.NovasQuarentenas);
        Assert.Equal(anterior, Assert.Single(Quarentena.Versoes));
        Assert.Equal(0, (await ExecutarAsync(2)).Arquivos);
        Assert.Equal([Raiz, Jogo, Raiz, Jogo], _pedidos);
    }

    [Fact]
    public async Task ProtecaoRespeitaPerfilENaoAceitaQuarentena()
    {
        await ExecutarAsync(1);
        _dados["dados"] = new byte[4096];
        await ExecutarAsync(2);
        Assert.Throws<InvalidDataException>(() => new ProtecaoSave(Config, Quarentena.Atual));
        var perfil = _raiz.CreateSubdirectory("Save/00000006/ABC");
        var pasta = Path.Combine(perfil.FullName, "JOGO");
        Directory.Move(Pasta, pasta);
        var historico = new HistoricoSave(pasta, "00000006");
        var config = new Configuracao
        {
            EnderecoPS3 = Config.EnderecoPS3, PastaRaiz = Config.PastaRaiz,
            Perfis = ["00000006", "00000007"], TimeoutSegundos = 10,
            ArquivosWebMan = Config.ArquivosWebMan
        };
        Assert.Throws<InvalidDataException>(() => new ProtecaoSave(Config, historico.Atual));
        var protegida = new ProtecaoSave(config, historico.Atual).Proteger(false, default);
        Assert.Equal(protegida, historico.AbrirProtegido().Atual);
        Assert.True(File.Exists(Path.Combine(protegida, "PARAM.SFO")));
    }

    [Fact]
    public async Task QuarentenaDanificadaNaoBloqueiaVersaoBoa()
    {
        _dados["dados"] = new byte[4096];
        await ExecutarAsync(1);
        Directory.Delete(Quarentena.Atual, true);
        _dados["dados"] = "boa"u8.ToArray();
        Assert.Equal(1, (await ExecutarAsync(2)).VersoesSalvas);
        Assert.Single(Historico.Versoes);
    }

    [Fact]
    public async Task ProtegidoSobreviveARotacaoSoTrocaComConfirmacaoECopiaCompleta()
    {
        await ExecutarAsync(1);
        var primeira = Historico.Atual;
        var copia = new ProtecaoSave(Config, primeira).Proteger(false, default);
        for (int i = 2; i <= 4; i++)
        {
            _dados["dados"][0] = (byte)i;
            await ExecutarAsync(i);
        }
        Assert.False(Directory.Exists(primeira));
        Assert.Equal(1, File.ReadAllBytes(Path.Combine(copia, "dados"))[0]);
        var selecao = new ProtecaoSave(Config, Historico.Atual);
        Assert.Equal(copia, selecao.Anterior);
        Assert.Throws<InvalidOperationException>(() => selecao.Proteger(false, default));
        Assert.Throws<OperationCanceledException>(() => selecao.Proteger(true, new CancellationToken(true)));
        Assert.True(Directory.Exists(copia));
        var nova = selecao.Proteger(true, default);
        Assert.False(Directory.Exists(copia));
        Assert.Equal(4, File.ReadAllBytes(Path.Combine(nova, "dados"))[0]);
        Assert.Equal(3, Historico.Versoes.Count());
        Assert.Throws<InvalidDataException>(() => new ProtecaoSave(Config, nova));
        Assert.Throws<InvalidDataException>(() => new ProtecaoSave(Config, Pasta));
        var falsa = Directory.CreateDirectory(Path.Combine(Pasta, "2025-12-20_15-00-00-000"));
        Assert.Throws<InvalidDataException>(() => new ProtecaoSave(Config, falsa.FullName));
        File.WriteAllBytes(Path.Combine(Historico.Versoes.First(), "dados"), new byte[4096]);
        var suspeita = new ProtecaoSave(Config, Historico.Versoes.First());
        Assert.Throws<InvalidDataException>(() => suspeita.Proteger(true, default));
        Assert.True(Directory.Exists(nova));
        Assert.Empty(_raiz.GetDirectories("*.tmp", SearchOption.AllDirectories));
    }

    private async Task<ResumoBackup> ExecutarAsync(int minuto, int mudarNaConsulta = 0, bool semData = false)
    {
        _pedidos.Clear();
        var consultas = 0;
        using var http = new HttpClient(new Simulador(rota =>
        {
            _pedidos.Add(rota);
            if (rota == Raiz)
                return new StringContent("""<table id="files"><tr><td><a href="JOGO/" class="d">JOGO</a></td></tr></table>""");
            if (rota != Jogo)
                return new ByteArrayContent(_dados[rota[Jogo.Length..]]);
            if (++consultas == mudarNaConsulta)
                minuto++;
            var linhas = _dados.Select(par =>
            {
                string hora = par.Key == "PARAM.SFO" ? "10:00" : $"10:{minuto:00}";
                string data = semData ? "?" : $"30-Aug-2025 {hora}";
                return $"""<tr><td><a href="{par.Key}" class="w">...</a></td><td>{par.Value.Length} b</td><td>{data}</td></tr>""";
            });
            return new StringContent($"<table id='files'>{string.Concat(linhas)}</table>");
        }));
        var resumo = new ResumoBackup();
        var cliente = new ClienteWebMan(http, TimeSpan.FromSeconds(10), intervaloListagemMs: 0);
        await new ServicoBackup(Config, cliente, resumo, []).ExecutarAsync(default, somenteSaves: true);
        return resumo;
    }

    private sealed class Simulador(Func<string, HttpContent> resposta) : HttpMessageHandler
    {
        private int _ativos;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage pedido, CancellationToken token)
        {
            Assert.Equal(1, Interlocked.Increment(ref _ativos));
            await Task.Yield();
            var conteudo = resposta(pedido.RequestUri!.AbsolutePath);
            Interlocked.Decrement(ref _ativos);
            return new HttpResponseMessage { Content = conteudo };
        }
    }

    public void Dispose() => _raiz.Delete(recursive: true);
}
