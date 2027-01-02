using System.Net;
using Xunit;

namespace PS3Backup.Tests;

public sealed class ClienteWebManTests : IDisposable
{
    private static readonly Uri Pasta = new("http://ps3/dev_hdd0/tmp/");
    private static readonly Uri Arquivo = new(Pasta, "wm_config.bin");
    private readonly DirectoryInfo _pasta = Directory.CreateTempSubdirectory("PS3BackupHttp-");
    private string Destino => Path.Combine(_pasta.FullName, "wm_config.bin");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RecusaListagemSuperdimensionadaSemRepetir(bool descoberta)
    {
        var servidor = new Simulador(() =>
        {
            var conteudo = new StringContent("ignorado");
            conteudo.Headers.ContentLength = 8 * 1024 * 1024 + 1;
            return new HttpResponseMessage { Content = conteudo };
        });
        using var http = new HttpClient(servidor);
        var cliente = Cliente(http);
        await Assert.ThrowsAsync<InvalidDataException>(() => cliente.LerPastaAsync(Pasta, default, descoberta));
        Assert.Equal(1, servidor.Pedidos);
    }

    [Fact]
    public async Task ContaSomenteListagensConcluidasSemIncluirFalhasOuDownloads()
    {
        var respostas = new Queue<HttpStatusCode>(
            [HttpStatusCode.NotFound, HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK]);
        var servidor = new Simulador(() => new HttpResponseMessage(respostas.Dequeue())
        {
            Content = new StringContent("conteúdo")
        });
        using var http = new HttpClient(servidor);
        var cliente = Cliente(http);

        await Assert.ThrowsAsync<HttpRequestException>(() => cliente.LerPastaAsync(Pasta, default));
        await cliente.LerPastaAsync(Pasta, default);
        await cliente.BaixarArquivoAsync(new ItemWebMan(Arquivo, "wm_config.bin", false), Destino, default);
        await cliente.LerPastaAsync(Pasta, default);

        Assert.Equal(2, cliente.Listagens);
        Assert.Equal(4, servidor.Pedidos);
    }

    [Fact]
    public async Task LimitaListagemMesmoSemContentLength()
    {
        var servidor = new Simulador(() =>
        {
            var origem = new SemTamanho();
            origem.SetLength(8 * 1024 * 1024 + 1);
            return new HttpResponseMessage { Content = new StreamContent(origem) };
        });
        using var http = new HttpClient(servidor);
        await Assert.ThrowsAsync<InvalidDataException>(() => Cliente(http).LerPastaAsync(Pasta, default));
        Assert.Equal(1, servidor.Pedidos);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConteudoParcialOuCodificadoComStatus200PreservaAnterior(bool parcial)
    {
        var servidor = new Simulador(() =>
        {
            var conteudo = new ByteArrayContent([1, 2, 3, 4]);
            if (parcial)
                conteudo.Headers.ContentRange = new(0, 3, 8);
            else
                conteudo.Headers.ContentEncoding.Add("gzip");
            return new HttpResponseMessage { Content = conteudo };
        });
        using var http = new HttpClient(servidor);
        File.WriteAllText(Destino, "anterior");
        var item = new ItemWebMan(Arquivo, "wm_config.bin", false);
        await Assert.ThrowsAsync<InvalidDataException>(() => Cliente(http).BaixarArquivoAsync(item, Destino, default));
        Assert.Equal("anterior", File.ReadAllText(Destino));
        Assert.Equal(1, servidor.Pedidos);
        Assert.Empty(_pasta.GetFiles("*.tmp"));
    }

    [Fact]
    public async Task RecusaConfiguracaoWebManVaziaNaPrimeiraCopia()
    {
        var servidor = new Simulador(() => new HttpResponseMessage { Content = new ByteArrayContent([]) });
        using var http = new HttpClient(servidor);
        var item = new ItemWebMan(Arquivo, "wm_config.bin", false);
        await Assert.ThrowsAsync<InvalidDataException>(() => Cliente(http).BaixarArquivoAsync(item, Destino, default));
        Assert.Empty(_pasta.GetFiles());
        Assert.Equal(1, servidor.Pedidos);
    }

    [Theory]
    [InlineData("http://ps3/mount.ps3")]
    [InlineData("http://ps3/dev_hdd0/tmp/delete.ps3")]
    [InlineData("http://ps3/dev_hdd0/tmp/a?rota=/restart.ps3")]
    [InlineData("http://ps3/dev_hdd0/tmp/%2563opy.ps3")]
    [InlineData("http://ps3/dev_blind/vsh/resource/explore/xmb/category_game.xml")]
    [InlineData("http://ps3/dev_flash/vsh/resource/explore/")]
    [InlineData("http://ps3/dev_flash/vsh/resource/explore/xmb2/a.xml")]
    [InlineData("http://ps3/dev_flash/vsh/resource/explore/xmb/%2563opy.ps3")]
    [InlineData("http://ps3/dev_flash/vsh/resource/explore/xmb/teste.xml?x=1")]
    public async Task BloqueiaAntesDeEncaminharAoHttpClient(string url)
    {
        var servidor = new Simulador(() => throw new InvalidOperationException());
        using var http = new HttpClient(servidor);
        var item = new ItemWebMan(new Uri(url), "wm_config.bin", false);
        await Assert.ThrowsAsync<InvalidDataException>(() => Cliente(http).BaixarArquivoAsync(item, Destino, default));
        Assert.Equal(0, servidor.Pedidos);
        Assert.Empty(_pasta.GetFiles());
    }

    [Fact]
    public async Task RespostaVaziaSemTamanhoNaoConfirmaConfiguracaoNemSubstituiCopia()
    {
        var servidor = new Simulador(() =>
        {
            var conteudo = new StreamContent(new SemTamanho());
            conteudo.Headers.ContentType = new("application/octet-stream");
            return new HttpResponseMessage { Content = conteudo };
        });
        using var http = new HttpClient(servidor);
        var cliente = Cliente(http);
        Assert.False(await cliente.TemConfiguracaoAsync(Arquivo, default));
        File.WriteAllText(Destino, "anterior");
        var item = new ItemWebMan(Arquivo, "wm_config.bin", false);
        await Assert.ThrowsAsync<InvalidDataException>(() => cliente.BaixarArquivoAsync(item, Destino, default));
        Assert.Equal("anterior", File.ReadAllText(Destino));
        Assert.Empty(_pasta.GetFiles("*.tmp"));
        Assert.Equal(2, servidor.Pedidos);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task InterrompeAposSobrecargaPersistenteMesmoComHttpAtivo(HttpStatusCode codigo)
    {
        bool ocupado = false;
        var servidor = new Simulador(() => new HttpResponseMessage(ocupado ? codigo : HttpStatusCode.OK));
        using var http = new HttpClient(servidor);
        var cliente = Cliente(http);
        await cliente.LerPastaAsync(Pasta, default);
        ocupado = true;
        await Assert.ThrowsAsync<HttpRequestException>(() => cliente.LerPastaAsync(Pasta, default));
        await Assert.ThrowsAsync<ConexaoInterrompidaException>(() => cliente.LerPastaAsync(Pasta, default));
        Assert.Equal(5, servidor.Pedidos);
    }

    private static ClienteWebMan Cliente(HttpClient http) =>
        new(http, TimeSpan.FromSeconds(5), intervaloListagemMs: 0);

    private sealed class SemTamanho : MemoryStream
    {
        public override bool CanSeek => false;
    }

    private sealed class Simulador(Func<HttpResponseMessage> responder) : HttpMessageHandler
    {
        public int Pedidos { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage pedido, CancellationToken token)
        {
            Pedidos++;
            return Task.FromResult(responder());
        }
    }

    public void Dispose() => _pasta.Delete(recursive: true);
}
