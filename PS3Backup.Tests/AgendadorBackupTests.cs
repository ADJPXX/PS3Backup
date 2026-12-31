using System.Net;
using System.Text.Json;
using Xunit;

namespace PS3Backup.Tests;

public class AgendadorBackupTests
{
    [Fact]
    public async Task ComecaImediatamenteEAdaptaAPausaAoUltimoCiclo()
    {
        using var cancelar = new CancellationTokenSource();
        var estados = new Queue<EstadoMonitoramento>([
            EstadoMonitoramento.Normal, EstadoMonitoramento.Lento,
            EstadoMonitoramento.Indisponivel, EstadoMonitoramento.Normal, EstadoMonitoramento.Normal
        ]);
        var pausas = new List<double>();
        await AgendadorBackup.ExecutarAsync(token =>
        {
            Assert.Equal(5 - estados.Count, pausas.Count);
            var estado = estados.Dequeue();
            if (estados.Count == 0)
                cancelar.Cancel();
            return Task.FromResult(estado);
        }, (tempo, token) =>
        {
            pausas.Add(tempo.TotalSeconds);
            return Task.CompletedTask;
        }, cancelar.Token);

        Assert.Equal([5d, 30d, 300d, 5d], pausas);
    }

    [Fact]
    public async Task CancelamentoSimultaneoAoCliqueNaoIniciaOutroCiclo()
    {
        using var cancelar = new CancellationTokenSource();
        int ciclos = 0;
        await AgendadorBackup.ExecutarAsync(token =>
        {
            ciclos++;
            return Task.FromResult(EstadoMonitoramento.Normal);
        }, (tempo, token) =>
        {
            cancelar.Cancel();
            return Task.CompletedTask;
        }, cancelar.Token);
        Assert.Equal(1, ciclos);
    }

    [Fact]
    public async Task AguardaOBackupEmCursoAntesDeAceitarOutroECancelaNaEspera()
    {
        using var cancelar = new CancellationTokenSource();
        var concluir = new TaskCompletionSource<EstadoMonitoramento>(TaskCreationOptions.RunContinuationsAsynchronously);
        var aguardando = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int ciclos = 0;
        var agenda = AgendadorBackup.ExecutarAsync(token =>
        {
            ciclos++;
            return concluir.Task;
        }, async (tempo, token) =>
        {
            aguardando.SetResult();
            await Task.Delay(Timeout.Infinite, token);
        }, cancelar.Token);

        Assert.Equal(1, ciclos);
        Assert.False(aguardando.Task.IsCompleted);
        concluir.SetResult(EstadoMonitoramento.Normal);
        await aguardando.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancelar.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => agenda);
        Assert.Equal(1, ciclos);
    }

    [Fact]
    public async Task SairDuranteOBackupCancelaSemAgendarOutro()
    {
        using var cancelar = new CancellationTokenSource();
        var agenda = AgendadorBackup.ExecutarAsync(async token =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return EstadoMonitoramento.Normal;
        },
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
                if (resultados.Count == 3)
                    cancelar.Cancel();
                return resultados[^1].Monitoramento;
            }, (pausa, _) =>
            {
                Assert.Equal(TimeSpan.FromSeconds(resultados.Count == 1 ? 300 : 5), pausa);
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
            Assert.Equal(0, resultados[2].Falhas);
            Assert.Equal(0, resultados[2].Arquivos);
            Assert.Equal(1, resultados[2].Inalterados);
            // Cada ciclo lê as três categorias duas vezes. Só o primeiro baixa o arquivo.
            Assert.Equal(13, servidor.Pedidos);
            Assert.Equal("wm", File.ReadAllText(Path.Combine(pasta.FullName, "WebMan", "wm_config.bin")));
        }
        finally
        {
            pasta.Delete(recursive: true);
        }
    }

    private sealed class Servidor : HttpMessageHandler
    {
        public int Pedidos { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage pedido, CancellationToken token)
        {
            Assert.Equal("127.0.0.1", pedido.RequestUri!.Host);
            Pedidos++;
            var conteudo = pedido.RequestUri.AbsolutePath switch
            {
                "/dev_hdd0/tmp/wm_config.bin" => "wm",
                "/dev_hdd0/tmp/" => "<table id='files'><tr><td><a class='w' href='wm_config.bin'>wm</a></td>" +
                                   "<td>2 b</td><td>30-Aug-2025 10:00</td></tr></table>",
                _ => "<table id='files'></table>"
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(conteudo) });
        }
    }
}
