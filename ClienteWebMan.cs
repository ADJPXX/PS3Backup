using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace PS3Backup;

internal sealed class ConexaoInterrompidaException(Exception causa)
    : Exception("O webMAN parou de responder. Backup interrompido para preservar o console e as cópias concluídas.", causa);

internal sealed class ClienteWebMan(HttpClient http, TimeSpan timeout, int intervaloListagemMs = 1500)
{
    private int _intervaloMs = 200;
    private bool _conectado;
    private int _falhasConsecutivas;
    private readonly RitmoListagens _ritmo = new(intervaloListagemMs);
    private long _fimUltimaResposta;

    public void IniciarIncremental() => _ritmo.IniciarIncremental();

    public Task AguardarGravacaoAsync(CancellationToken token)
    {
        _ritmo.DesativarAceleracao();
        return Task.Delay(intervaloListagemMs == 0 ? 0 : 3000, token);
    }

    public Task<string> LerPastaAsync(Uri url, CancellationToken cancelamento, bool descoberta = false) =>
        RequisitarAsync(url, LerHtmlAsync, cancelamento, descoberta);

    private static async Task<string> LerHtmlAsync(HttpContent conteudo, CancellationToken token)
    {
        try
        {
            return await conteudo.ReadAsStringAsync(token);
        }
        catch (InvalidOperationException ex)
        {
            throw new InvalidDataException("Não foi possível decodificar a listagem do webMAN.", ex);
        }
    }

    public Task<long> BaixarArquivoAsync(ItemWebMan item, string caminho, CancellationToken cancelamento)
    {
        _ritmo.DesativarAceleracao();
        return RequisitarAsync(item.Url, (conteudo, token) => GravarAsync(conteudo, caminho, item.Tamanho, token), cancelamento);
    }

    public Task<bool> TemConfiguracaoAsync(Uri url, CancellationToken cancelamento) =>
        RequisitarAsync(url, (conteudo, _) => Task.FromResult(
            conteudo.Headers.ContentType?.MediaType is "application/octet-stream" or "application/binary"
            && conteudo.Headers.ContentLength != 0), cancelamento);

    private async Task<T> RequisitarAsync<T>(Uri url, Func<HttpContent, CancellationToken, Task<T>> ler,
        CancellationToken cancelamento, bool descoberta = false)
    {
        int tentativas = descoberta ? 1 : 2;
        bool listagem = url.AbsolutePath.EndsWith('/');
        // O webMAN pode esgotar conexões mesmo com pedidos sequenciais de arquivos pequenos.
        if (!descoberta && _conectado)
        {
            var espera = listagem
                ? _ritmo.EsperaRestante(Stopwatch.GetElapsedTime(_fimUltimaResposta))
                : TimeSpan.FromMilliseconds(_intervaloMs);
            await Task.Delay((int)Math.Ceiling(espera.TotalMilliseconds), cancelamento);
        }

        for (int tentativa = 1; ; tentativa++)
        {
            using var limite = CancellationTokenSource.CreateLinkedTokenSource(cancelamento);
            // Na descoberta, não espera o timeout completo em cada endereço sem resposta.
            limite.CancelAfter(descoberta ? TimeSpan.FromMilliseconds(350) : timeout);
            try
            {
                var inicio = Stopwatch.GetTimestamp();
                using var resposta = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, limite.Token);
                if (resposta.StatusCode != HttpStatusCode.OK)
                {
                    if (!descoberta)
                        _ritmo.DesativarAceleracao();
                    throw new HttpRequestException($"HTTP {(int)resposta.StatusCode} ({resposta.ReasonPhrase})",
                        null, resposta.StatusCode);
                }

                if (descoberta)
                {
                    limite.CancelAfter(timeout);
                    await resposta.Content.LoadIntoBufferAsync(8 * 1024 * 1024, limite.Token);
                }

                var resultado = await ler(resposta.Content, limite.Token);
                if (listagem && !descoberta)
                    _ritmo.RegistrarResposta(Stopwatch.GetElapsedTime(inicio));
                _conectado = true;
                _falhasConsecutivas = 0;
                return resultado;
            }
            catch (Exception ex) when (!cancelamento.IsCancellationRequested && Transitoria(ex))
            {
                bool servidorOcupado = ex is HttpRequestException { StatusCode: not null };
                if (!descoberta && (_conectado || servidorOcupado))
                    _ritmo.Recuar();
                var motivo = ex is OperationCanceledException
                    ? $"Tempo limite de {timeout.TotalSeconds} s excedido."
                    : ex.Message;
                bool queda = _conectado && !descoberta &&
                    ex is HttpIOException or HttpRequestException { StatusCode: null } or OperationCanceledException;
                if (tentativa == tentativas)
                {
                    if (queda && ++_falhasConsecutivas >= 2)
                        throw new ConexaoInterrompidaException(ex);
                    if (ex is OperationCanceledException)
                        throw new TimeoutException(motivo, ex);
                    throw;
                }

                // Após queda de uma conexão ativa, deixa o servidor recuperar os recursos
                // e reduz o ritmo pelo restante do backup. Não atrasa a descoberta inicial.
                var pausa = (listagem && _conectado) || servidorOcupado
                    ? _ritmo.EsperaRestante(TimeSpan.Zero)
                    : TimeSpan.FromMilliseconds(500);
                if (queda)
                {
                    pausa = TimeSpan.FromSeconds(35);
                    _intervaloMs = Math.Min(800, _intervaloMs * 2);
                }
                Console.WriteLine($"[AVISO] {url.AbsolutePath} | {motivo} Nova tentativa em {pausa.TotalSeconds} s.");
                await Task.Delay(pausa, cancelamento);
            }
            finally
            {
                _fimUltimaResposta = Stopwatch.GetTimestamp();
            }
        }
    }

    private static bool Transitoria(Exception ex) => ex switch
    {
        HttpRequestException erro => erro.StatusCode is null or HttpStatusCode.RequestTimeout
            or HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError,
        // Uma falha de gravação local não se resolve baixando o mesmo arquivo outra vez.
        HttpIOException or EndOfStreamException or IOException { InnerException: SocketException }
            or OperationCanceledException => true,
        _ => false
    };

    private static async Task<long> GravarAsync(HttpContent conteudo, string caminho, long? tamanho, CancellationToken token)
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
                    throw new EndOfStreamException($"Download incompleto ({bytes} de {esperado} bytes).");
                if (tamanho.HasValue && bytes != tamanho)
                    throw new InvalidDataException($"O tamanho baixado ({bytes}) difere da listagem ({tamanho}).");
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
