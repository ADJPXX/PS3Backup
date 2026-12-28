using System.Net;
using System.Text.Json;
using Xunit;

namespace PS3Backup.Tests;

public class AgendadorBackupTests
{
    [Theory]
    [InlineData(0, 600)]
    [InlineData(43, 557)]
    [InlineData(600, 600)]
    [InlineData(660, 540)]
    [InlineData(1520, 280)]
    public async Task ComecaImediatamenteEPulaOsHorariosVencidos(int duracao, int espera)
    {
        using var cancelar = new CancellationTokenSource();
        var relogio = new Relogio();
        var inicios = new List<long>();
        await AgendadorBackup.ExecutarAsync(token =>
        {
            inicios.Add(relogio.GetTimestamp());
            relogio.Avancar(TimeSpan.FromSeconds(duracao));
            if (inicios.Count == 2)
                cancelar.Cancel();
            return Task.CompletedTask;
        }, (tempo, token) =>
        {
            Assert.Equal(TimeSpan.FromSeconds(espera), tempo);
            relogio.Avancar(tempo);
            return Task.CompletedTask;
        }, cancelar.Token, relogio);

        Assert.Equal([0L, TimeSpan.FromSeconds(duracao + espera).Ticks], inicios);
    }

    [Fact]
    public async Task AguardaOBackupEmCursoAntesDeAceitarOutroECancelaNaEspera()
    {
        using var cancelar = new CancellationTokenSource();
        var concluir = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var aguardando = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int ciclos = 0;
        var agenda = AgendadorBackup.ExecutarAsync(token =>
        {
            ciclos++;
            return concluir.Task;
        }, (tempo, token) =>
        {
            aguardando.SetResult();
            return Task.Delay(Timeout.Infinite, token);
        }, cancelar.Token);

        Assert.Equal(1, ciclos);
        Assert.False(aguardando.Task.IsCompleted);
        concluir.SetResult();
        await aguardando.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancelar.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => agenda);
        Assert.Equal(1, ciclos);
    }

    [Fact]
    public async Task SairDuranteOBackupCancelaSemAgendarOutro()
    {
        using var cancelar = new CancellationTokenSource();
        var agenda = AgendadorBackup.ExecutarAsync(token => Task.Delay(Timeout.Infinite, token),
            (_, _) => throw new InvalidOperationException("Espera inesperada."), cancelar.Token);
        cancelar.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => agenda);
    }

    [Fact]
    public async Task AposFalhaReleAConfiguracaoComOMesmoClienteHttp()
    {
        var pasta = Directory.CreateTempSubdirectory("PS3BackupCiclos-");
        try
        {
            var arquivo = Path.Combine(pasta.FullName, "appsettings.json");
            File.WriteAllText(arquivo, "{");
            using var cancelar = new CancellationTokenSource();
            var servidor = new Servidor();
            using var http = new HttpClient(servidor);
            var resultados = new List<ResumoBackup>();
            await AgendadorBackup.ExecutarAsync(async token =>
            {
                resultados.Add(await Program.ExecutarBackupAsync(http, arquivo, token));
                if (resultados.Count == 2)
                    cancelar.Cancel();
            }, (_, _) =>
            {
                File.WriteAllText(arquivo, JsonSerializer.Serialize(new
                {
                    EnderecoPS3 = "http://127.0.0.1",
                    PastaRaiz = pasta.FullName,
                    Perfis = new[] { "00000006" },
                    TimeoutSegundos = 30,
                    ArquivosWebMan = new[] { "/dev_hdd0/tmp/wm_config.bin" }
                }));
                return Task.CompletedTask;
            }, cancelar.Token);

            Assert.Equal(1, resultados[0].Falhas);
            Assert.Equal(0, resultados[1].Falhas);
            Assert.Equal(1, resultados[1].Arquivos);
            Assert.Equal(4, servidor.Pedidos);
            Assert.Equal("wm", File.ReadAllText(Path.Combine(pasta.FullName, "WebMan", "wm_config.bin")));
        }
        finally
        {
            pasta.Delete(recursive: true);
        }
    }

    private sealed class Relogio : TimeProvider
    {
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _ticks;
        public void Avancar(TimeSpan intervalo) => _ticks += intervalo.Ticks;
    }

    private sealed class Servidor : HttpMessageHandler
    {
        public int Pedidos { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage pedido, CancellationToken token)
        {
            Assert.Equal("127.0.0.1", pedido.RequestUri!.Host);
            Pedidos++;
            var conteudo = pedido.RequestUri.AbsolutePath == "/dev_hdd0/tmp/wm_config.bin"
                ? "wm"
                : "<table id='files'></table>";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(conteudo) });
        }
    }
}
