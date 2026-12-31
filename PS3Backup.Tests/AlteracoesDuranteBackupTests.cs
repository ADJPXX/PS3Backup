using System.Net;
using Xunit;

namespace PS3Backup.Tests;

[Collection("Registro do console")]
public sealed class AlteracoesDuranteBackupTests : IDisposable
{
    private const string Perfil = "00000006";
    private const string Save = "/dev_hdd0/home/" + Perfil + "/savedata/";
    private const string Trophy = "/dev_hdd0/home/" + Perfil + "/trophy/";
    private const string Tmp = "/dev_hdd0/tmp/";
    private const string Config = Tmp + "wm_config.bin";
    private const string Jogo = Save + "JOGO/";
    private const string Novo = Save + "NOVO/";
    private readonly DirectoryInfo _raiz = Directory.CreateTempSubdirectory("PS3BackupMudancas-");
    private readonly List<string> _pedidos = [];
    private string Local(string caminho) => Path.Combine(_raiz.FullName, caminho);
    private HistoricoSave Historico(string id) => new(Local("Save/ABC/" + id), Perfil);

    [Theory]
    [InlineData(Jogo + "dados", "Save")]
    [InlineData(Trophy + "trofeu.dat", "Trophy")]
    [InlineData(Config, "WebMan")]
    public async Task MonitoraTodasAsCategoriasECopiaSoOArquivoQueMudouEntreCiclos(string arquivo, string categoria)
    {
        using var cancelar = new CancellationTokenSource();
        int ciclo = 0;
        await AgendadorBackup.ExecutarAsync(async token =>
        {
            ciclo++;
            int Minuto(string rota) => ciclo > 1 && rota == arquivo ? 2 : 1;
            var resumo = await ExecutarAsync(rota => rota switch
            {
                Save => Lista(Pasta("JOGO")),
                Jogo => Lista(Sfo + Arquivo("dados", Minuto(Jogo + "dados"))),
                Trophy => Lista(Arquivo("trofeu.dat", Minuto(Trophy + "trofeu.dat"))),
                Tmp => Lista(Arquivo("wm_config.bin", Minuto(Config))),
                Jogo + "dados" or Trophy + "trofeu.dat" or Config => new StringContent(Minuto(rota) == 2 ? "novo" : "bom!"),
                _ => null
            });

            Assert.Equal(0, resumo.Falhas);
            Assert.Equal(ciclo == 1 ? 4 : ciclo == 2 ? 1 : 0, resumo.Arquivos);
            if (ciclo == 2)
                Assert.Single(_pedidos, p => p == arquivo);
            if (ciclo == 3)
                cancelar.Cancel();
            return resumo.Monitoramento;
        }, (pausa, token) =>
        {
            Assert.Equal(TimeSpan.FromSeconds(5), pausa);
            return Task.CompletedTask;
        }, cancelar.Token);

        var pasta = categoria == "Save" ? Historico("JOGO").Atual : Local(categoria);
        Assert.Equal("novo", File.ReadAllText(Path.Combine(pasta, Path.GetFileName(arquivo))));
        Assert.Equal(categoria == "Save" ? 2 : 1, Historico("JOGO").Versoes.Count());
    }

    [Fact]
    public async Task PrimeiroSaveCriaPastaAntesAusenteNoConsole()
    {
        var resumo = await ExecutarAsync(rota => rota switch
        {
            Save when !_pedidos.Contains(Config) => throw new HttpRequestException("Ausente", null, HttpStatusCode.NotFound),
            Save => Lista(Pasta("NOVO")),
            Novo => Lista(Sfo + Arquivo("dados")),
            Novo + "dados" => new StringContent("novo"),
            _ => null
        });
        Assert.Equal(0, resumo.Falhas);
        Assert.Equal(1, resumo.VersoesSalvas);
        Assert.Equal("novo", File.ReadAllText(Path.Combine(Historico("NOVO").Atual, "dados")));
    }

    [Theory]
    [InlineData("novo", 2)]
    [InlineData("bom!", 1)]
    public async Task ReleSoArquivoDoMinutoAtualSemDuplicarVersaoIgual(string final, int versoes)
    {
        var resumo = await ExecutarAsync(rota => rota switch
        {
            Save => Lista(Pasta("JOGO")),
            Jogo => Lista(Sfo + Arquivo("dados", minuto: 2)),
            Jogo + "dados" => new StringContent(_pedidos.Count(r => r == rota) == 1 ? "bom!" : final),
            _ => null
        }, somenteSaves: true, relogio: new Relogio());

        Assert.Equal(0, resumo.Falhas);
        Assert.Equal(versoes, resumo.VersoesSalvas);
        Assert.Equal(final, File.ReadAllText(Path.Combine(Historico("JOGO").Atual, "dados")));
        Assert.Equal(2, _pedidos.Count(r => r == Jogo + "dados"));
        Assert.Single(_pedidos, r => r == Jogo + "PARAM.SFO");
    }

    [Fact]
    public async Task NaoDuplicaDownloadsQuandoSoMudaAOrdemDaListagem()
    {
        var resumo = await ExecutarAsync(rota => rota switch
        {
            Save => Lista(Pasta("JOGO")),
            Jogo => Lista(_pedidos.Contains(Config) ? Arquivo("dados") + Sfo : Sfo + Arquivo("dados")),
            Jogo + "dados" => new StringContent("bom!"),
            _ => null
        });

        Assert.Equal((1, 3, 0, 0), (resumo.VersoesSalvas, resumo.Arquivos, resumo.Inalterados, resumo.Falhas));
        Assert.Equal(4, _pedidos.Count(r => r == Jogo));
        Assert.Single(_pedidos, r => r == Jogo + "dados");
    }

    [Fact]
    public async Task FalhaNaReleituraDeUmJogoPreservaHistoricoEPermiteNovoSave()
    {
        var resumo = await ExecutarAsync(rota => rota switch
        {
            Save => Lista(Pasta("JOGO") + (_pedidos.Contains(Config) ? Pasta("NOVO") : "")),
            Jogo when _pedidos.Contains(Config) => new StringContent("<html>erro</html>"),
            Jogo or Novo => Lista(Sfo + Arquivo("dados")),
            Jogo + "dados" => new StringContent("bom!"),
            Novo + "dados" => new StringContent("novo"),
            _ => null
        });
        Assert.Equal((2, 1), (resumo.VersoesSalvas, resumo.Falhas));
        Assert.Contains(Jogo, resumo.CriarAviso(true)!.Value.Texto);
        Assert.Single(Historico("JOGO").Versoes);
        Assert.Single(Historico("NOVO").Versoes);
    }

    [Fact]
    public async Task IncluiSaveCriadoDuranteCopiaDoWebManMesmoComRaizInicialVazia()
    {
        var resumo = await ExecutarAsync(rota => rota switch
        {
            Save => Lista(_pedidos.Contains(Config) ? Pasta("NOVO") : ""),
            Novo => Lista(Sfo + Arquivo("dados")),
            Novo + "dados" => new StringContent("novo"),
            _ => null
        });

        Assert.Equal(0, resumo.Falhas);
        Assert.Equal(1, resumo.VersoesSalvas);
        Assert.Equal("novo", File.ReadAllText(Path.Combine(Historico("NOVO").Atual, "dados")));
        Assert.True(File.Exists(Local("Save/ABC/NOVO/COMO RESTAURAR.txt")));
        Assert.Equal(2, _pedidos.Count(r => r == Save));
        Assert.Equal(3, _pedidos.Count(r => r == Novo));
        Assert.Single(_pedidos, r => r == Novo + "dados");
    }

    [Fact]
    public async Task DetectaSubpastaAlteradaDepoisDaPrimeiraCopiaSemMudarDataDaPasta()
    {
        const string sub = Jogo + "sub/";
        HttpContent? Responder(string rota)
        {
            var mudou = _pedidos.Contains(Trophy);
            return rota switch
            {
                Save => Lista(Pasta("JOGO")),
                Jogo => Lista(Sfo + Pasta("sub")),
                sub => Lista(Arquivo("dados", mudou ? 2 : 1)),
                sub + "dados" => new StringContent(mudou ? "novo" : "bom!"),
                _ => null
            };
        }
        var resumo = await ExecutarAsync(Responder);
        Assert.Equal(0, resumo.Falhas);
        Assert.Equal(2, resumo.VersoesSalvas);
        Assert.Equal(["bom!", "novo"], Historico("JOGO").Versoes.Select(p => File.ReadAllText(Path.Combine(p, "sub/dados"))));
        Assert.Single(_pedidos, r => r == Jogo + "PARAM.SFO");
        Assert.Equal(2, _pedidos.Count(r => r == sub + "dados"));
        Assert.Equal(0, resumo.Inalterados);
    }

    [Fact]
    public async Task ReconfereSaveInalteradoNoCicloParcialESomenteBaixaDiferencas()
    {
        var alterar = false;
        HttpContent? Responder(string rota)
        {
            var mudou = alterar && _pedidos.Count(r => r == Jogo) > 1;
            return rota switch
            {
                Save => Lista(Pasta("JOGO")),
                Jogo => Lista(Sfo + Arquivo("dados", mudou ? 2 : 1)),
                Jogo + "dados" => new StringContent(mudou ? "novo" : "bom!"),
                _ => null
            };
        }

        await ExecutarAsync(Responder, somenteSaves: true);
        alterar = true;
        var resumo = await ExecutarAsync(Responder, somenteSaves: true);
        Assert.Equal((1, 1, 1, 0), (resumo.VersoesSalvas, resumo.Arquivos, resumo.Inalterados, resumo.Falhas));
        Assert.Equal("novo", File.ReadAllText(Path.Combine(Historico("JOGO").Atual, "dados")));
        Assert.Equal([Save, Jogo, Save, Jogo, Jogo, Jogo + "dados", Jogo], _pedidos);
    }

    [Fact]
    public async Task CopiaCadaAlteracaoAntesDeConferirOProximoJogo()
    {
        var resumo = await ExecutarAsync(rota =>
        {
            var mudou = _pedidos.Contains(Config);
            return rota switch
            {
                Save => Lista(Pasta("JOGO") + Pasta("NOVO")),
                Jogo or Novo => Lista(Sfo + Arquivo("dados", mudou ? 2 : 1)),
                Jogo + "dados" or Novo + "dados" => new StringContent(mudou ? "novo" : "bom!"),
                _ => null
            };
        });

        Assert.Equal(0, resumo.Falhas);
        Assert.Equal(4, resumo.VersoesSalvas);
        var conferencia = _pedidos.Skip(_pedidos.LastIndexOf(Save)).ToList();
        Assert.Equal([Save, Jogo, Jogo, Jogo + "dados", Jogo, Novo, Novo, Novo + "dados", Novo], conferencia);
        foreach (var id in new[] { "JOGO", "NOVO" })
            Assert.Equal(["bom!", "novo"], Historico(id).Versoes.Select(p => File.ReadAllText(Path.Combine(p, "dados"))));
    }

    [Fact]
    public async Task MudancaContinuaNaConferenciaNaoSubstituiVersaoEstavelNemIniciaOutraRodada()
    {
        var log = new StringWriter();
        using var registro = new RegistroBackup(log);
        var resumo = await ExecutarAsync(rota => rota switch
        {
            Save => Lista(Pasta("JOGO")),
            Jogo => Lista(Sfo + Arquivo("dados", Math.Max(1, _pedidos.Count(r => r == Jogo) - 2))),
            Jogo + "dados" => new StringContent("bom!"),
            _ => null
        });
        Assert.Equal(1, resumo.Rejeitadas);
        resumo.ExibirDestaques();
        Assert.Contains($"[Conferência] [ALTERADO] {Jogo}dados", log.ToString());
        Assert.Contains($"[Save | antes do download] [ALTERADO] {Jogo}dados", log.ToString());
        var detalhes = log.ToString().Split("[DESTAQUES]").Last();
        Assert.Contains("[Inicial] [CÓPIA PRESERVADA]", detalhes);
        Assert.Contains(Path.GetFullPath(Historico("JOGO").Atual), detalhes);
        Assert.Contains("[Conferência] [REJEITADA]", detalhes);
        Assert.Contains("antes do download", detalhes);
        Assert.Contains("Histórico preservado", detalhes);
        Assert.Contains(Path.Combine("ABC", "JOGO"), resumo.CriarAviso(true)!.Value.Texto);
        Assert.Single(Historico("JOGO").Versoes);
        Assert.Equal(2, _pedidos.Count(r => r == Save));
        Assert.Single(_pedidos, r => r == Jogo + "dados");
        Assert.Empty(_raiz.GetDirectories("*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task ReconfereTrofeusEConfiguracoesSemCopiarOutrosArquivos()
    {
        const string pasta = Trophy + "_TROPSYS_/";
        var resumo = await ExecutarAsync(rota =>
        {
            bool mudou = _pedidos.Contains(Config);
            return rota switch
            {
                Trophy => Lista(Pasta("_TROPSYS_")),
                pasta => Lista(Arquivo("dados", mudou ? 2 : 1)),
                pasta + "dados" => new StringContent(mudou ? "novo" : "bom!"),
                Tmp => Lista(Arquivo("wm_config.bin", mudou ? 2 : 1) + Arquivo("ignorado")),
                Config => new StringContent(_pedidos.Count(r => r == Config) == 1 ? "bom!" : "novo"),
                _ => null
            };
        });
        Assert.Equal(0, resumo.Falhas);
        Assert.Equal("novo", File.ReadAllText(Local("Trophy/_TROPSYS_/dados")));
        Assert.Equal("novo", File.ReadAllText(Local("WebMan/wm_config.bin")));
        Assert.DoesNotContain(Tmp + "ignorado", _pedidos);
        Assert.Equal(2, _pedidos.Count(r => r == Tmp));
    }

    [Fact]
    public async Task RegistraCadaArquivoInalteradoEAsDuasPassagensComHora()
    {
        const string sistema = Trophy + "_TROPSYS_/";
        HttpContent? Responder(string rota) => rota switch
        {
            Save => Lista(Pasta("JOGO")),
            Jogo => Lista(Sfo + Arquivo("dados")),
            Trophy => Lista(Pasta("_TROPSYS_")),
            sistema => Lista(Arquivo("trop")),
            Jogo + "dados" or sistema + "trop" => new StringContent("bom!"),
            _ => null
        };

        await ExecutarAsync(Responder);
        var log = new StringWriter();
        using var registro = new RegistroBackup(log);
        var resumo = await ExecutarAsync(Responder);
        Assert.Null(resumo.CriarAviso(true));
        Assert.Equal(0, resumo.Arquivos);
        Assert.Equal(4, resumo.Inalterados);
        Assert.Equal(10, _pedidos.Count);
        var linhas = log.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.All(linhas, l => Assert.Matches(@"^\[\d{4}-\d\d-\d\d \d\d:\d\d:\d\d\.\d{3}\] ", l));
        foreach (var url in new[] { Jogo + "PARAM.SFO", Jogo + "dados", sistema + "trop", Config })
            Assert.Contains(linhas, l => l.Contains($"[INALTERADO] {url}"));
        foreach (var url in new[] { Jogo, sistema, Config })
            Assert.Contains(linhas, l => l.Contains("[Conferência]") && l.Contains($"[SEM MUDANÇAS] {url}"));
    }

    [Fact]
    public async Task RecusaColisaoIntroduzidaDuranteBackup()
    {
        var resumo = await ExecutarAsync(rota => rota switch
        {
            Save => Lista(Pasta("JOGO") + (_pedidos.Contains(Config) ? Pasta("jogo") : "")),
            Jogo => Lista(Sfo + Arquivo("dados")),
            Jogo + "dados" => new StringContent("bom!"),
            _ => null
        });
        Assert.Equal(1, resumo.Falhas);
        Assert.Single(Historico("JOGO").Versoes);
        Assert.DoesNotContain(Save + "jogo/", _pedidos);
    }

    private static string Sfo => Arquivo("PARAM.SFO", tamanho: SaveSimulado.Sfo().Length);
    private static string Pasta(string nome) => $"<tr><td><a class='d' href='{nome}/'>...</a></td></tr>";
    private static string Arquivo(string nome, int minuto = 1, int tamanho = 4) =>
        $"<tr><td><a class='w' href='{nome}'>...</a></td><td>{tamanho} b</td>" +
        $"<td>30-Aug-2025 10:{minuto:00}</td></tr>";
    private static HttpContent Lista(string itens) => new StringContent($"<table id='files'>{itens}</table>");

    private sealed class Relogio : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2025, 8, 30, 10, 2, 40, TimeSpan.Zero);
    }

    private async Task<ResumoBackup> ExecutarAsync(Func<string, HttpContent?> resposta, bool somenteSaves = false,
        TimeProvider? relogio = null)
    {
        _pedidos.Clear();
        using var http = new HttpClient(new Simulador(rota =>
        {
            _pedidos.Add(rota);
            return resposta(rota) ?? (rota switch
            {
                Save or Trophy => Lista(""),
                Tmp => Lista(Arquivo("wm_config.bin")),
                Config => new StringContent("conf"),
                Jogo + "PARAM.SFO" or Novo + "PARAM.SFO" => new ByteArrayContent(SaveSimulado.Sfo()),
                _ => throw new InvalidOperationException("Pedido inesperado de " + rota)
            });
        }));
        var config = new Configuracao
        {
            EnderecoPS3 = new Uri("http://ps3"),
            PastaRaiz = _raiz.FullName,
            Perfis = [Perfil],
            TimeoutSegundos = 10,
            ArquivosWebMan = [Config]
        };
        var resumo = new ResumoBackup();
        var cliente = new ClienteWebMan(http, TimeSpan.FromSeconds(10), intervaloListagemMs: 0);
        await new ServicoBackup(config, cliente, resumo, [], relogio).ExecutarAsync(default, somenteSaves);
        return resumo;
    }

    private sealed class Simulador(Func<string, HttpContent> resposta) : HttpMessageHandler
    {
        private int _ativos;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage pedido, CancellationToken token)
        {
            Assert.Equal(1, Interlocked.Increment(ref _ativos));
            try
            {
                await Task.Yield();
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = resposta(pedido.RequestUri!.AbsolutePath) };
            }
            catch (HttpRequestException ex) when (ex.StatusCode.HasValue)
            {
                return new HttpResponseMessage(ex.StatusCode.Value);
            }
            finally
            {
                Interlocked.Decrement(ref _ativos);
            }
        }
    }

    public void Dispose() => _raiz.Delete(recursive: true);
}
