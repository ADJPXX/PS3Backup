using System.Net;

namespace PS3Backup;

internal sealed class ClienteWebMan(HttpClient http, TimeSpan timeout)
{
    private int _intervaloMs = 200;
    private bool _conectado;

    public Task<string> LerPastaAsync(Uri url, CancellationToken cancelamento, bool descoberta = false) =>
        RequisitarAsync(url, (conteudo, token) => conteudo.ReadAsStringAsync(token), cancelamento, descoberta);

    public Task<long> BaixarArquivoAsync(Uri url, string caminho, CancellationToken cancelamento) =>
        RequisitarAsync(url, (conteudo, token) => GravarAsync(conteudo, caminho, token), cancelamento);

    public Task<bool> TemConfiguracaoAsync(Uri url, CancellationToken cancelamento) =>
        RequisitarAsync(url, (conteudo, _) => Task.FromResult(
            conteudo.Headers.ContentType?.MediaType is "application/octet-stream" or "application/binary"
            && conteudo.Headers.ContentLength != 0), cancelamento);

    private async Task<T> RequisitarAsync<T>(Uri url, Func<HttpContent, CancellationToken, Task<T>> ler,
        CancellationToken cancelamento, bool descoberta = false)
    {
        int tentativas = descoberta ? 1 : 2;
        // O webMAN pode esgotar conexões mesmo com pedidos sequenciais de arquivos pequenos.
        if (!descoberta && _conectado)
            await Task.Delay(_intervaloMs, cancelamento);

        for (int tentativa = 1; ; tentativa++)
        {
            using var limite = CancellationTokenSource.CreateLinkedTokenSource(cancelamento);
            // Na descoberta, não espera o timeout completo em cada endereço sem resposta.
            limite.CancelAfter(descoberta ? TimeSpan.FromMilliseconds(350) : timeout);
            try
            {
                using var resposta = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, limite.Token);
                if (resposta.StatusCode != HttpStatusCode.OK)
                    throw new HttpRequestException($"HTTP {(int)resposta.StatusCode} ({resposta.ReasonPhrase})",
                        null, resposta.StatusCode);

                if (descoberta)
                {
                    limite.CancelAfter(timeout);
                    await resposta.Content.LoadIntoBufferAsync(8 * 1024 * 1024, limite.Token);
                }

                var resultado = await ler(resposta.Content, limite.Token);
                if (!descoberta)
                    _conectado = true;
                return resultado;
            }
            catch (Exception ex) when (!cancelamento.IsCancellationRequested && Transitoria(ex))
            {
                var motivo = ex is OperationCanceledException
                    ? $"Tempo limite de {timeout.TotalSeconds} s excedido."
                    : ex.Message;
                if (tentativa == tentativas)
                {
                    if (ex is OperationCanceledException)
                        throw new TimeoutException(motivo, ex);
                    throw;
                }

                // Após queda de uma conexão ativa, deixa o servidor recuperar os recursos
                // e reduz o ritmo pelo restante do backup. Não atrasa a descoberta inicial.
                var pausa = TimeSpan.FromMilliseconds(500);
                if (_conectado && ex is HttpIOException or HttpRequestException { StatusCode: null })
                {
                    pausa = TimeSpan.FromSeconds(35);
                    _intervaloMs = Math.Min(800, _intervaloMs * 2);
                }
                Console.WriteLine($"[AVISO] {url.AbsolutePath} | {motivo} Nova tentativa em {pausa.TotalSeconds} s.");
                await Task.Delay(pausa, cancelamento);
            }
        }
    }

    private static bool Transitoria(Exception ex) => ex switch
    {
        HttpRequestException erro => erro.StatusCode is null or HttpStatusCode.RequestTimeout
            or HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError,
        IOException or OperationCanceledException => true,
        _ => false
    };

    private static async Task<long> GravarAsync(HttpContent conteudo, string caminho, CancellationToken token)
    {
        if (string.Equals(conteudo.Headers.ContentType?.MediaType, "text/html", StringComparison.OrdinalIgnoreCase)
            && Path.GetExtension(caminho).ToLowerInvariant() is not (".htm" or ".html"))
            throw new InvalidDataException("O webMAN retornou uma página HTML em vez do arquivo solicitado.");

        // O temporário fica no mesmo volume para que a troca do arquivo seja uma única operação.
        var temporario = Path.Combine(Path.GetDirectoryName(caminho)!, $"{Guid.NewGuid():N}.tmp");
        await using var origem = await conteudo.ReadAsStreamAsync(token);
        var destino = new FileStream(temporario, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            81920, FileOptions.Asynchronous);
        try
        {
            long bytes;
            await using (destino)
            {
                await origem.CopyToAsync(destino, token);
                bytes = destino.Length;
                if (conteudo.Headers.ContentLength is long esperado && bytes != esperado)
                    throw new IOException($"Download incompleto ({bytes} de {esperado} bytes).");
            }

            token.ThrowIfCancellationRequested();
            File.Move(temporario, caminho, overwrite: true);
            return bytes;
        }
        catch
        {
            File.Delete(temporario);
            throw;
        }
    }
}
