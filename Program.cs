using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace PS3Backup;

public static class Program
{
    public static async Task<int> Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        var tempo = Stopwatch.StartNew();
        var resumo = new ResumoBackup();
        using var cancelamento = new CancellationTokenSource();
        Console.CancelKeyPress += (_, evento) =>
        {
            evento.Cancel = true;
            cancelamento.Cancel();
        };

        try
        {
            var configuracao = Configuracao.Carregar(Configuracao.CaminhoPadrao());
            using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
            {
                // O cliente aplica o limite por tentativa, inclusive durante a leitura do corpo.
                Timeout = Timeout.InfiniteTimeSpan
            };
            var cliente = new ClienteWebMan(http, TimeSpan.FromSeconds(configuracao.TimeoutSegundos));
            var servico = new ServicoBackup(configuracao, cliente, resumo);
            await servico.ExecutarAsync(cancelamento.Token);
            return resumo.Falhas == 0 ? 0 : 1;
        }
        catch (OperationCanceledException) when (cancelamento.IsCancellationRequested)
        {
            Console.WriteLine("Backup cancelado.");
            return 130;
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or ArgumentException
                                   or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            resumo.RegistrarFalha("Inicialização", ex.Message);
            return 1;
        }
        finally
        {
            Console.WriteLine($"\nResumo | {resumo.Arquivos} arquivo(s) baixado(s) | " +
                              $"{resumo.Inalterados} inalterado(s) | {resumo.Falhas} falha(s) | " +
                              $"{resumo.Bytes:N0} bytes transferidos | Tempo decorrido: {tempo.Elapsed:hh\\:mm\\:ss\\.fff}");
        }
    }
}
