using System.Text;
using Xunit;

namespace PS3Backup.Tests;

public sealed class TrofeusIncrementaisTests : IDisposable
{
    private const string Perfil = "00000006";
    private const string Id = "NPWR00132_00";
    private const string Tmp = "/dev_hdd0/tmp/";
    private const string Config = Tmp + "wm_config.bin";
    private static readonly byte[] Sfm = [0x45, 1, 0xff, 0, .. new byte[60], .. Encoding.UTF8.GetBytes(
        $"<trophyconf><npcommid>{Id}</npcommid><title-name>GTA IV</title-name></trophyconf>")];
    private readonly DirectoryInfo _raiz = Directory.CreateTempSubdirectory("PS3BackupTrofeus-");
    private readonly List<string> _pedidos = [];
    private string Trophy => Path.Combine(_raiz.FullName, "Trophy");
    private string Jogo => Path.Combine(Trophy, "GTA IV", Id);
    private string Indice => Path.Combine(_raiz.FullName, ".ps3backup.json");
    private static string Remoto(string perfil) => $"/dev_hdd0/home/{perfil}/trophy/";

    [Fact]
    public async Task AgrupaDiretamentePorJogoESoBaixaOArquivoAlterado()
    {
        var primeiro = await ExecutarAsync();
        var remoto = Remoto(Perfil);
        Assert.Equal(4, primeiro.Arquivos);
        Assert.Equal(Sfm, File.ReadAllBytes(Path.Combine(Jogo, "TROPCONF.SFM")));
        Assert.Equal(Perfil, File.ReadAllText(Path.Combine(Jogo, "TROPUSR.DAT")));
        Assert.Equal(Perfil, File.ReadAllText(Path.Combine(Trophy, "_TROPSYS_", "TROPSYS.DAT")));
        Assert.False(Directory.Exists(Path.Combine(Trophy, Id)));
        Assert.Empty(Directory.GetDirectories(Jogo));
        ConferirPedidos(remoto + Id + "/TROPCONF.SFM", remoto + Id + "/TROPUSR.DAT",
            remoto + "_TROPSYS_/TROPSYS.DAT", Config);

        var indice = File.ReadAllBytes(Indice);
        var igual = await ExecutarAsync();
        Assert.Equal((0, 4), (igual.Arquivos, igual.Inalterados));
        Assert.Equal(indice, File.ReadAllBytes(Indice));
        ConferirPedidos();

        var alterado = await ExecutarAsync(mudou: true);
        Assert.Equal((1, 3), (alterado.Arquivos, alterado.Inalterados));
        Assert.Equal("alterado", File.ReadAllText(Path.Combine(Jogo, "TROPUSR.DAT")));
        Assert.False(Directory.Exists(Path.Combine(Trophy, Id)));
        ConferirPedidos(remoto + Id + "/TROPUSR.DAT");
    }

    [Fact]
    public async Task MigraPastaAntigaComMesmoIndiceSemBaixarArquivos()
    {
        await ExecutarAsync();
        var indice = File.ReadAllBytes(Indice);
        Directory.Move(Jogo, Path.Combine(Trophy, Id));

        var resumo = await ExecutarAsync();
        Assert.Equal((0, 4), (resumo.Arquivos, resumo.Inalterados));
        Assert.Equal(indice, File.ReadAllBytes(Indice));
        Assert.Equal(Perfil, File.ReadAllText(Path.Combine(Jogo, "TROPUSR.DAT")));
        Assert.False(Directory.Exists(Path.Combine(Trophy, Id)));
        ConferirPedidos();
    }

    [Fact]
    public async Task MesmoJogoEmDoisPerfisMantemDadosEIndicesSeparados()
    {
        string[] perfis = [Perfil, "00000007"];
        await ExecutarAsync(perfis: perfis);
        var resumo = await ExecutarAsync(mudou: true, perfis: perfis);

        Assert.Equal((1, 6), (resumo.Arquivos, resumo.Inalterados));
        Assert.Equal([Remoto(Perfil) + Id + "/TROPUSR.DAT"], _pedidos.Where(p => !p.EndsWith('/')));
        foreach (var perfil in perfis)
        {
            var raizPerfil = Path.Combine(Trophy, perfil);
            Assert.Equal(perfil == Perfil ? "alterado" : perfil,
                File.ReadAllText(Path.Combine(raizPerfil, "GTA IV", Id, "TROPUSR.DAT")));
            Assert.Equal(perfil, File.ReadAllText(Path.Combine(raizPerfil, "_TROPSYS_", "TROPSYS.DAT")));
        }
    }

    private void ConferirPedidos(params string[] downloads)
    {
        var remoto = Remoto(Perfil);
        string[] esperados = [$"/dev_hdd0/home/{Perfil}/savedata/", remoto, remoto + Id + "/",
            remoto + "_TROPSYS_/", Tmp, .. downloads];
        Assert.Equal(esperados.Order(), _pedidos.Order());
    }

    private async Task<ResumoBackup> ExecutarAsync(bool mudou = false, string[]? perfis = null)
    {
        _pedidos.Clear();
        var config = new Configuracao
        {
            EnderecoPS3 = new Uri("http://ps3"),
            PastaRaiz = _raiz.FullName,
            Perfis = perfis ?? [Perfil],
            TimeoutSegundos = 10,
            ArquivosWebMan = [Config]
        };

        var rotas = new Dictionary<string, Func<HttpContent>>
        {
            [Tmp] = () => Listagem(Arquivo("wm_config.bin", 2)),
            [Config] = () => new StringContent("wm")
        };
        foreach (var perfil in config.Perfis)
        {
            var remoto = Remoto(perfil);
            bool alterado = mudou && perfil == Perfil;
            rotas[$"/dev_hdd0/home/{perfil}/savedata/"] = () => Listagem("");
            rotas[remoto] = () => Listagem(Pasta(Id) + Pasta("_TROPSYS_"));
            rotas[remoto + Id + "/"] = () => Listagem(Arquivo("TROPUSR.DAT", 8, alterado) +
                                               Arquivo("TROPCONF.SFM", Sfm.Length));
            rotas[remoto + Id + "/TROPUSR.DAT"] = () => new StringContent(alterado ? "alterado" : perfil);
            rotas[remoto + Id + "/TROPCONF.SFM"] = () => new ByteArrayContent(Sfm);
            rotas[remoto + "_TROPSYS_/"] = () => Listagem(Arquivo("TROPSYS.DAT", 8));
            rotas[remoto + "_TROPSYS_/TROPSYS.DAT"] = () => new StringContent(perfil);
        }

        using var http = new HttpClient(new Simulador(rota =>
        {
            _pedidos.Add(rota);
            return rotas[rota]();
        }));
        var cliente = new ClienteWebMan(http, TimeSpan.FromSeconds(10), intervaloListagemMs: 0);
        var resumo = new ResumoBackup();
        await new ServicoBackup(config, cliente, resumo, []).ExecutarAsync(default);
        Assert.Equal(0, resumo.Falhas);
        return resumo;
    }

    private static HttpContent Listagem(string linhas) => new StringContent($"<table id='files'>{linhas}</table>");
    private static string Pasta(string nome) => $"<tr><td><a class='d' href='{nome}/'>...</a></td></tr>";

    private static string Arquivo(string nome, int bytes, bool mudou = false) =>
        $"<tr><td><a class='w' href='{nome}'>...</a></td><td>{bytes} b</td>" +
        $"<td>30-Aug-2025 {(mudou ? "15:05" : "15:00")}</td></tr>";

    private sealed class Simulador(Func<string, HttpContent> consultar) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage pedido, CancellationToken token)
        {
            Assert.Equal(HttpMethod.Get, pedido.Method);
            Assert.Equal("ps3", pedido.RequestUri!.Host);
            return Task.FromResult(new HttpResponseMessage { Content = consultar(pedido.RequestUri.PathAndQuery) });
        }
    }

    public void Dispose() => _raiz.Delete(recursive: true);
}
