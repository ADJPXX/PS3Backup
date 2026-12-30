using System.Net;
using System.Text.Json;
using Xunit;

namespace PS3Backup.Tests;

public class AgendadorBackupTests
{
    [Theory]
    [InlineData(0, 300, true)]
    [InlineData(43, 257, true)]
    [InlineData(300, 300, false)]
    [InlineData(360, 240, false)]
    [InlineData(600, 300, false)]
    [InlineData(660, 240, false)]
    [InlineData(1520, 280, false)]
    public async Task ComecaImediatamenteEPulaOsHorariosVencidos(int duracao, int espera, bool parcial)
    {
        using var cancelar = new CancellationTokenSource();
        var relogio = new Relogio();
        var inicios = new List<(long, bool)>();
        await AgendadorBackup.ExecutarAsync((token, somenteSaves) =>
        {
            inicios.Add((relogio.GetTimestamp(), somenteSaves));
            relogio.Avancar(TimeSpan.FromSeconds(duracao));
            if (inicios.Count == 2)
                cancelar.Cancel();
            return Task.CompletedTask;
        }, (tempo, token) =>
        {
            Assert.Equal(TimeSpan.FromSeconds(espera), tempo);
            relogio.Avancar(tempo);
            return Task.FromResult(false);
        }, cancelar.Token, relogio);

        Assert.Equal([(0L, false), (TimeSpan.FromSeconds(duracao + espera).Ticks, parcial)], inicios);
    }

    [Fact]
    public async Task AlternaVerificacoesEReiniciaAContagemAposAcaoManual()
    {
        using var cancelar = new CancellationTokenSource();
        var relogio = new Relogio();
        var inicios = new List<(long, bool)>();
        await AgendadorBackup.ExecutarAsync((token, somenteSaves) =>
        {
            inicios.Add((relogio.GetTimestamp() / TimeSpan.TicksPerMinute, somenteSaves));
            relogio.Avancar(TimeSpan.FromSeconds(somenteSaves ? 20 : 43));
            if (inicios.Count == 6)
                cancelar.Cancel();
            return Task.CompletedTask;
        }, (tempo, token) =>
        {
            bool manual = inicios.Count == 3;
            relogio.Avancar(manual ? tempo - TimeSpan.FromMinutes(3) : tempo);
            return Task.FromResult(manual);
        }, cancelar.Token, relogio);

        Assert.Equal([(0L, false), (5L, true), (10L, false), (12L, false), (17L, true), (22L, false)], inicios);
    }

    [Fact]
    public async Task AposEsperaProlongadaFazUmaUnicaVerificacaoCompleta()
    {
        using var cancelar = new CancellationTokenSource();
        var relogio = new Relogio();
        var ciclos = new List<bool>();
        await AgendadorBackup.ExecutarAsync((token, somenteSaves) =>
        {
            ciclos.Add(somenteSaves);
            if (ciclos.Count == 3)
                cancelar.Cancel();
            return Task.CompletedTask;
        }, (tempo, token) =>
        {
            Assert.Equal(TimeSpan.FromMinutes(5), tempo);
            relogio.Avancar(ciclos.Count == 1 ? TimeSpan.FromHours(2) : tempo);
            return Task.FromResult(false);
        }, cancelar.Token, relogio);

        Assert.Equal([false, false, true], ciclos);
    }

    [Fact]
    public async Task AguardaOBackupEmCursoAntesDeAceitarOutroECancelaNaEspera()
    {
        using var cancelar = new CancellationTokenSource();
        var concluir = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var aguardando = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int ciclos = 0;
        var agenda = AgendadorBackup.ExecutarAsync((token, somenteSaves) =>
        {
            ciclos++;
            return concluir.Task;
        }, async (tempo, token) =>
        {
            aguardando.SetResult();
            await Task.Delay(Timeout.Infinite, token);
            return false;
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
        var agenda = AgendadorBackup.ExecutarAsync((token, _) => Task.Delay(Timeout.Infinite, token),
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
            await AgendadorBackup.ExecutarAsync(async (token, somenteSaves) =>
            {
                resultados.Add(await Program.ExecutarBackupAsync(http, arquivo, token, somenteSaves));
                if (resultados.Count == 3)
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
                return Task.FromResult(false);
            }, cancelar.Token);

            Assert.Equal(1, resultados[0].Falhas);
            Assert.Equal(0, resultados[1].Falhas);
            Assert.Equal(0, resultados[1].Arquivos);
            Assert.Equal(0, resultados[2].Falhas);
            Assert.Equal(1, resultados[2].Arquivos);
            // Duas consultas no ciclo de saves e sete no completo, incluindo
            // as conferências das três listagens e um único download.
            Assert.Equal(9, servidor.Pedidos);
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
